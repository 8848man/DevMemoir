using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using DevMemoir.App.Capture;
using DevMemoir.App.Data;
using Microsoft.Data.Sqlite;

namespace DevMemoir.App;

public partial class App : Application
{
    private Mutex? _instanceLock;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Contains("--self-test-capture"))
        {
            await RunCaptureSelfTest();
            return;
        }
        if (e.Args.Contains("--self-test-store"))
        {
            try { StoreSelfTest.Run(); Shutdown(0); }
            catch { Shutdown(1); }
            return;
        }
        if (e.Args.Contains("--self-test-session-index"))
        {
            try { SessionIndexSelfTest.Run(); Shutdown(0); }
            catch { Shutdown(1); }
            return;
        }
        if (e.Args.Contains("--self-test-refine"))
        {
            try { RefineSelfTest.Run(); Shutdown(0); }
            catch { Shutdown(1); }
            return;
        }
        if (e.Args.Contains("--self-test-event-pipe"))
        {
            try { await DevEventPipeSelfTest.RunAsync(); Shutdown(0); }
            catch { Shutdown(1); }
            return;
        }
        if (e.Args.Contains("--self-test-ui"))
        {
            await RunUiSelfTest();
            return;
        }
        if (e.Args.Contains("--self-test-privacy-ui"))
        {
            await PrivacyUiSelfTest.RunAsync();
            return;
        }
        if (e.Args.Contains("--self-test-mouse-hook"))
        {
            var hook = new MouseClickHook((_, _) => { });
            try
            {
                for (var i = 0; i < 2; i++)
                {
                    if (!hook.Start() || hook.ThreadManagedId == Environment.CurrentManagedThreadId)
                        throw new InvalidOperationException("Mouse hook did not start on a dedicated thread.");
                    hook.Stop();
                }
                Shutdown(0);
            }
            catch { Shutdown(1); }
            return;
        }
        if (e.Args.Contains("--self-test-exclusion"))
        {
            try { CaptureExclusionSelfTest.Run(); Shutdown(0); }
            catch { Shutdown(1); }
            return;
        }
        var instanceLock = new Mutex(true, "Local\\DevMemoir.SingleInstance", out var firstInstance);
        if (!firstInstance)
        {
            // This process does not own the mutex; releasing it in OnExit would throw.
            instanceLock.Dispose();
            MessageBox.Show("DevMemoir가 이미 실행 중입니다.");
            Shutdown();
            return;
        }
        _instanceLock = instanceLock;
        var window = new MainWindow();
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_instanceLock is not null)
        {
            _instanceLock.ReleaseMutex();
            _instanceLock.Dispose();
        }
        base.OnExit(e);
    }

    private async Task RunCaptureSelfTest()
    {
        var resultPath = Path.Combine(Path.GetTempPath(), "devmemoir-capture-check.json");
        var root = Path.Combine(Path.GetTempPath(), "DevMemoirCaptureTest-" + Guid.NewGuid().ToString("N"));
        var window = new Window
        {
            Title = "DevMemoir capture test window",
            Width = 360,
            Height = 230,
            Left = 20,
            Top = 20,
            ShowActivated = false,
            Background = Brushes.DarkSlateBlue,
            Content = new TextBlock
            {
                Text = "DevMemoir test frame",
                Foreground = Brushes.White,
                FontSize = 28,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            }
        };
        try
        {
            window.Show();
            await Task.Delay(600);
            var handle = new WindowInteropHelper(window).Handle;
            var windowTitle = window.Title;
            var uiHeartbeats = 0;
            var heartbeat = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            heartbeat.Tick += (_, _) => uiHeartbeats++;
            heartbeat.Start();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var png = await Task.Run(() => new WgcCapture().CapturePngAsync(handle, CancellationToken.None));
            watch.Stop();
            var (identity, saved) = await Task.Run(() =>
            {
                var identity = WgcCapture.PixelIdentity(png);
                var store = new AppStore(root);
                var session = store.StartSession();
                var saved = store.SaveCapture(session, new WindowInfo(handle, "DevMemoir.App", windowTitle), "self-test", png, identity);
                if (store.ListCaptures().Single().Id != saved.Id) throw new InvalidOperationException("Capture did not reach the timeline store.");
                return (identity, saved);
            });
            heartbeat.Stop();
            File.WriteAllText(resultPath, JsonSerializer.Serialize(new
            {
                success = true, bytes = png.Length, identity.Width, identity.Height,
                pixelHash = identity.PixelHash, captureMs = watch.ElapsedMilliseconds,
                savedOccurrence = saved.Id, newPayload = saved.NewPayload, uiHeartbeats
            }));
        }
        catch (Exception ex)
        {
            File.WriteAllText(resultPath, JsonSerializer.Serialize(new { success = false, error = ex.ToString() }));
            Environment.ExitCode = 1;
        }
        finally
        {
            window.Close();
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            Shutdown(Environment.ExitCode);
        }
    }

    private async Task RunUiSelfTest()
    {
        var root = Path.Combine(Path.GetTempPath(), "DevMemoirUiTest-" + Guid.NewGuid().ToString("N"));
        var emptyWindow = new MainWindow(root) { Width = 1200, Height = 800, Left = -12000, Top = -12000, ShowActivated = false };
        try
        {
            emptyWindow.Show();
            await Task.Delay(100);
            if (emptyWindow.SessionEmptyText.Visibility != Visibility.Visible
                || emptyWindow.ProjectEmptyText.Visibility != Visibility.Visible)
                throw new InvalidOperationException("첫 실행의 빈 세션·프로젝트 안내가 보이지 않습니다.");
            SaveUiFrame(emptyWindow, "devmemoir-ui-empty.png");
        }
        finally { emptyWindow.Close(); }
        var store = new AppStore(root);
        var session = store.StartSession();
        var pixels = Enumerable.Repeat((byte)125, 64 * 64 * 4).ToArray();
        var source = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, pixels, 64 * 4);
        var frame = new PngBitmapEncoder();
        frame.Frames.Add(BitmapFrame.Create(source));
        using var imageBytes = new MemoryStream();
        frame.Save(imageBytes);
        var capture = store.SaveCapture(session, new Capture.WindowInfo(IntPtr.Zero, "Test IDE", "테스트 작업 화면"), "창 전환", imageBytes.ToArray());
        var projectOnlyCapture = store.SaveCapture(session, new Capture.WindowInfo(IntPtr.Zero, "Test IDE", "보관만 한 장면"), "유휴 확인", imageBytes.ToArray());
        if (store.SimilarityGroupForCapture(capture.Id) is null)
            throw new InvalidOperationException("합성 장면 묶음이 저장되지 않았습니다.");
        store.EndSession(session);
        var project = store.AddProject("DevMemoir 시험 프로젝트");
        var content = store.AddContent(project, "첫 가치 검증 글");
        store.AddCaptureToContent(content, capture.Id);
        store.SetContentCaption(content, capture.Id, "작업 결과 화면");
        store.SetProjectCapture(project, projectOnlyCapture.Id, true);
        var window = new MainWindow(root) { Width = 1200, Height = 800, Left = -12000, Top = -12000, ShowActivated = false };
        try
        {
            window.Show();
            await Task.Delay(300);
            SaveUiFrame(window, "devmemoir-ui-gallery.png");
            if (window.SessionCardsPanel.Visibility != Visibility.Visible || window.SessionList.Items.Count != 1)
                throw new InvalidOperationException("타임라인 첫 화면에 세션 카드가 보이지 않습니다.");
            window.SessionList.SelectedItem = null;
            window.SessionList.SelectedIndex = 0;
            if (window.SessionGalleryPanel.Visibility != Visibility.Visible || !window.DeleteSessionButton.IsEnabled)
                throw new InvalidOperationException("세션 카드에서 장면 갤러리를 열 수 없습니다.");
            SaveUiFrame(window, "devmemoir-ui-session-gallery.png");
            var expandButton = FindVisual<Button>(window.TimelineList,
                button => Equals(button.Content, "유사 장면 펼치기/접기"));
            if (expandButton is null) throw new InvalidOperationException("유사 묶음 펼치기 버튼이 보이지 않습니다.");
            expandButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (window.TimelineList.Items[0] is not CaptureRow { IsSimilarityExpanded: true } expanded
                || expanded.SimilarityMembers.Count != 2)
                throw new InvalidOperationException("유사 묶음의 발생 두 건이 펼쳐지지 않았습니다.");
            SaveUiFrame(window, "devmemoir-ui-similarity-expanded.png");
            window.TimelineList.SelectedIndex = 0;
            if (window.SessionList.Items.Count != 1 || window.TimelineList.Items.Count != 1
                || window.ProjectList.Items.Count != 1 || window.ContentList.Items.Count != 1
                || window.BundleList.Items.Count != 1 || window.ProjectOnlyList.Items.Count != 2
                || window.DetailProjectList.Items.Count != 1)
                throw new InvalidOperationException("세션·프로젝트·콘텐츠 계층의 UI 바인딩이 예상과 다릅니다.");
            for (var page = 0; page < window.Pages.Items.Count; page++)
            {
                window.Pages.SelectedIndex = page;
                SaveUiFrame(window, "devmemoir-ui-check-" + page + ".png");
            }
            window.Pages.SelectedIndex = 0;
            window.TimelineList.SelectedIndex = 0;
            window.DetailProjectList.SelectedIndex = 0;
            if (window.DetailContentPanel.Visibility != Visibility.Visible || window.DetailContentList.Items.Count != 1)
                throw new InvalidOperationException("장면 상세 안에서 프로젝트→콘텐츠 관계를 열 수 없습니다.");
            SaveUiFrame(window, "devmemoir-ui-detail-content.png");
            window.Pages.SelectedIndex = 1;
            window.ProjectList.SelectedIndex = 0;
            if (window.ContentWorkspacePanel.Visibility != Visibility.Visible
                || window.ProjectOverviewPanel.Visibility != Visibility.Visible
                || window.ContentEditorSurface.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("프로젝트 카드에서 프로젝트 화면을 열 수 없습니다.");
            SaveUiFrame(window, "devmemoir-ui-content-workspace.png");
            window.ContentList.SelectedIndex = 0;
            if (window.ContentDetailHeader.Visibility != Visibility.Visible
                || window.ProjectOverviewPanel.Visibility != Visibility.Collapsed
                || window.ContentEditorSurface.Visibility != Visibility.Visible
                || window.BundleList.Visibility != Visibility.Visible
                || window.BundleList.Items.Count != 1)
                throw new InvalidOperationException("콘텐츠 선택이 전용 상세 화면으로 이동하지 않았습니다.");
            SaveUiFrame(window, "devmemoir-ui-content-detail.png");
            var refineButton = FindVisual<Button>(window.ContentEditorSurface, button => Equals(button.Content, "정제"));
            if (refineButton is null) throw new InvalidOperationException("콘텐츠 정제 진입점이 없습니다.");
            refineButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (window.RefineSidebar.Visibility != Visibility.Visible || window.RefineInputText.Text != "content · 입력 1장")
                throw new InvalidOperationException("정제 패널이 콘텐츠 입력으로 열리지 않았습니다.");
            window.RefineOmitCombo.SelectedIndex = 3;
            if (!window.ConfirmRefineButton.IsEnabled || window.RefinePreviewList.Items.Count != 1)
                throw new InvalidOperationException("정제 미리보기가 장면을 보여주지 않습니다.");
            SaveUiFrame(window, "devmemoir-ui-refine-preview.png");
            var closeRefine = FindVisual<Button>(window.RefineSidebar, button => Equals(button.Content, "×"));
            closeRefine?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (window.RefineSidebar.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("정제 패널 취소가 동작하지 않았습니다.");
            window.ContentDetailBackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (window.ProjectOverviewPanel.Visibility != Visibility.Visible
                || window.ContentEditorSurface.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("콘텐츠 상세에서 프로젝트 화면으로 돌아오지 못했습니다.");
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "devmemoir-ui-error.txt"), ex.ToString());
            Environment.ExitCode = 1;
        }
        finally
        {
            window.Close();
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            Shutdown(Environment.ExitCode);
        }
    }

    private static void SaveUiFrame(Window window, string filename)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap(1200, 800, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(Path.GetTempPath(), filename));
        encoder.Save(file);
    }

    private static T? FindVisual<T>(DependencyObject root, Func<T, bool> predicate) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match && predicate(match)) return match;
            var nested = FindVisual(child, predicate);
            if (nested is not null) return nested;
        }
        return null;
    }
}
