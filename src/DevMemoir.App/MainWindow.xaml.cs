using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DevMemoir.App.Capture;
using DevMemoir.App.Data;
using Microsoft.Data.Sqlite;

namespace DevMemoir.App;

public partial class MainWindow : Window
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo { public uint Size; public uint Time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInputInfo info);
    [DllImport("user32.dll")] private static extern bool FlashWindow(IntPtr handle, bool invert);

    private static readonly string OwnProcessName = GetOwnProcessName();
    private readonly AppStore _store;
    private readonly CancellationTokenSource _fingerprintBackfillCancellation = new();
    private readonly bool _runFingerprintBackfill;
    private readonly bool _skipCaptureForSelfTest;
    private readonly DevEventPipeServer? _eventPipe;
    private bool _eventInputPausedReported;
    private readonly WgcCapture _capturer = new();
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<IntPtr, string> _lastPixels = [];
    private string? _sessionId;
    private IntPtr _lastWindow;
    private bool _capturing;
    private Task? _captureTask;
    private bool _closingAfterCapture;
    private bool _stopping;
    private bool _recordingActive;
    private bool _wasIdle;
    private bool _excludedRun;
    private long? _expandedSimilarityGroup;
    private readonly RepeatAlertTracker _repeatAlerts = new();
    private readonly MouseClickHook _mouseHook;
    private DateTimeOffset _lastCaptureAt = DateTimeOffset.MinValue;
    private DateTimeOffset _clickDue = DateTimeOffset.MaxValue;
    private IntPtr _clickWindow;
    private List<CaptureRow> _rows = [];
    private List<CaptureRow> _selectedRows = [];
    private List<PublicationRow> _publications = [];
    private List<ContentRow> _contents = [];
    private long? _selectedContentId;
    private bool _contentDetailOpen;
    private long? _selectedProjectId;
    private string? _selectedSessionId;
    private long? _detailProjectId;
    private long? _detailCaptureId;
    private CaptureRow? _detailRow;
    private bool _refreshing;
    private int _recordingEpoch;
    private bool _loading;
    private bool _captureViewDirty;
    private const int GalleryPageSize = 100;
    private int _galleryPage;

    public MainWindow(string? dataRoot = null, bool enableEventPipeForSelfTest = false, bool skipCaptureForSelfTest = false)
    {
        InitializeComponent();
        _store = new AppStore(dataRoot);
        _runFingerprintBackfill = dataRoot is null;
        _skipCaptureForSelfTest = skipCaptureForSelfTest;
        if (dataRoot is null || enableEventPipeForSelfTest)
            _eventPipe = new DevEventPipeServer(HandleDevEventAsync);
        _store.EndInterruptedSessions();
        _mouseHook = new MouseClickHook((window, clickedAt) =>
        {
            if (Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (!_recordingActive) return;
                _clickWindow = window;
                _clickDue = clickedAt.AddMilliseconds(750);
            });
        });
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += Tick;
        PublicationDate.SelectedDate = DateTime.Today;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _eventPipe?.Start();
        _loading = true;
        var settings = _store.Settings;
        ExcludedAppsText.Text = string.Join(", ", settings.ExcludedProcesses ?? []);
        ExcludedWindowsText.Text = string.Join(Environment.NewLine, settings.ExcludedWindowTitles ?? []);
        CleanupStartText.Text = (settings.CleanupStartBytes / (double)(1L << 30)).ToString("0.##");
        HardCapText.Text = (settings.HardCapBytes / (double)(1L << 30)).ToString("0.##");
        CleanupCandidateDaysText.Text = settings.CleanupCandidateDays.ToString();
        RepeatAlertEnabledCheck.IsChecked = settings.RepeatAlertEnabled;
        RepeatAlertCountText.Text = settings.RepeatAlertCount.ToString();
        SimilarityThresholdText.Text = (settings.SimilarityThreshold * 100).ToString("0.##");
        StoragePathText.Text = "로컬 자료 위치: " + _store.Root;
        PrivacySummaryText.Text = PrivacyNotice.Text(_store.Root);
        AcceptedNoticeVersionText.Text = $"수락한 고지 버전: {settings.ConsentNoticeVersion} · 현재 버전: {PrivacyNotice.Version}";
        UpdateSessionIndexUi();
        _loading = false;
        if (settings.RecordingEnabled && !settings.Paused)
        {
            if (!settings.ConsentGranted || PrivacyNotice.NeedsConsent(settings.ConsentNoticeVersion))
                _store.Settings = settings with { Paused = true };
            else
            {
                _sessionId = _store.StartSession();
                _selectedSessionId = _sessionId;
                if (!_skipCaptureForSelfTest) _timer.Start();
            }
        }
        if (Pages.SelectedIndex < 0) Pages.SelectedIndex = 0;
        RefreshAll();
        UpdateNavigation();
        if (_runFingerprintBackfill) _ = BackfillFingerprintsAsync();
    }

    private async Task BackfillFingerprintsAsync()
    {
        var progress = new Progress<(int Completed, int Total)>(value =>
        {
            if (value.Total > 0) SetStatus($"기존 장면 지문 계산 중 · {value.Completed}/{value.Total}");
        });
        try
        {
            var result = await Task.Run(() => _store.BackfillFingerprints(_fingerprintBackfillCancellation.Token, progress));
            if (result.Total > 0 && !_fingerprintBackfillCancellation.IsCancellationRequested)
                SetStatus(result.Completed == result.Total
                    ? $"기존 장면 지문 계산 완료 · {result.Completed}/{result.Total}"
                    : $"기존 장면 지문 일부를 계산하지 못했습니다 · {result.Completed}/{result.Total}");
            if (!_fingerprintBackfillCancellation.IsCancellationRequested)
            {
                await Task.Run(() => _store.BackfillSimilarity(_fingerprintBackfillCancellation.Token));
                if (IsActive) RefreshAll();
                else _captureViewDirty = true;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { SetStatus("기존 장면 지문 계산을 마치지 못했습니다. 다음 시작 때 이어 합니다."); }
    }

    // Keep the synthetic pipe check on the production request handler without starting capture.
    internal string BeginEventPipeSelfTestSession()
    {
        if (_eventPipe is null || _sessionId is not null)
            throw new InvalidOperationException("Event pipe self-test is not ready.");
        _sessionId = _store.StartSession();
        _store.Settings = _store.Settings with { RecordingEnabled = true, Paused = false };
        return _sessionId;
    }

    internal void PauseEventPipeSelfTestSession() =>
        _store.Settings = _store.Settings with { Paused = true };

    private void OnActivated(object sender, EventArgs e)
    {
        if (_captureViewDirty) RefreshAll();
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        _fingerprintBackfillCancellation.Cancel();
        if (!_closingAfterCapture && _captureTask is { IsCompleted: false } pending)
        {
            e.Cancel = true;
            _closingAfterCapture = true;
            _timer.Stop();
            _recordingEpoch++;
            try { await pending; }
            finally { Close(); }
            return;
        }
        _recordingEpoch++;
        _repeatAlerts.ResetRun();
        RepeatAlertBanner.Visibility = Visibility.Collapsed;
        _timer.Stop();
        _mouseHook.Stop();
        _eventPipe?.Dispose();
        if (_sessionId is not null) _store.EndSession(_sessionId);
    }

    private void StartClicked(object sender, RoutedEventArgs e)
    {
        if (_stopping) return;
        var settings = _store.Settings;
        if (!settings.ConsentGranted || PrivacyNotice.NeedsConsent(settings.ConsentNoticeVersion))
        {
            if (!PrivacyNotice.ShowConsent(this, _store.Root)) return;
            settings = settings with { ConsentGranted = true, ConsentNoticeVersion = PrivacyNotice.Version };
        }
        settings = settings with { RecordingEnabled = true, Paused = false };
        _store.Settings = settings;
        AcceptedNoticeVersionText.Text = $"수락한 고지 버전: {settings.ConsentNoticeVersion} · 현재 버전: {PrivacyNotice.Version}";
        _eventInputPausedReported = false;
        _recordingEpoch++;
        if (_sessionId is null)
        {
            _repeatAlerts.ResetSession();
            _sessionId = _store.StartSession();
            _selectedSessionId = _sessionId;
        }
        _lastWindow = IntPtr.Zero;
        if (!_skipCaptureForSelfTest) _timer.Start();
        SetStatus("기록 중 · 다른 창으로 이동하면 활성 창을 촬영합니다.");
        RefreshAll();
    }

    private void PauseClicked(object sender, RoutedEventArgs e)
    {
        var settings = _store.Settings;
        if (!settings.RecordingEnabled) return;
        if (settings.Paused && (!settings.ConsentGranted || PrivacyNotice.NeedsConsent(settings.ConsentNoticeVersion)))
        {
            if (!PrivacyNotice.ShowConsent(this, _store.Root)) return;
            settings = settings with { ConsentGranted = true, ConsentNoticeVersion = PrivacyNotice.Version };
            AcceptedNoticeVersionText.Text = $"수락한 고지 버전: {settings.ConsentNoticeVersion} · 현재 버전: {PrivacyNotice.Version}";
        }
        _store.Settings = settings with { Paused = !settings.Paused };
        if (_store.Settings.Paused) _store.RecordGap(_sessionId, "manual_paused");
        _repeatAlerts.ResetRun();
        RepeatAlertBanner.Visibility = Visibility.Collapsed;
        if (!_store.Settings.Paused) _eventInputPausedReported = false;
        _recordingEpoch++;
        if (_store.Settings.Paused) _timer.Stop();
        else
        {
            if (_sessionId is null) _sessionId = _store.StartSession();
            _lastWindow = IntPtr.Zero;
            if (!_skipCaptureForSelfTest) _timer.Start();
        }
        RefreshStatus();
    }

    private async void StopClicked(object sender, RoutedEventArgs e)
    {
        if (_stopping) return;
        _stopping = true;
        var completedSessionId = _sessionId;
        _timer.Stop();
        _recordingEpoch++;
        _store.Settings = _store.Settings with { RecordingEnabled = false, Paused = false };
        _eventInputPausedReported = false;
        _repeatAlerts.ResetSession();
        RepeatAlertBanner.Visibility = Visibility.Collapsed;
        StartButton.IsEnabled = false;
        PauseButton.IsEnabled = false;
        StopButton.IsEnabled = false;
        if (_captureTask is { } pending) await pending;
        if (_closingAfterCapture) return;
        if (_sessionId is not null) _store.EndSession(_sessionId);
        _sessionId = null;
        _stopping = false;
        RefreshAll();
        if (completedSessionId is not null && _store.ListCapturesForSession(completedSessionId).Count > 0)
            OfferSessionProjectAssignment(completedSessionId);
    }

    private void OfferSessionProjectAssignment(string sessionId)
    {
        var session = _store.ListSessions().FirstOrDefault(s => s.Id == sessionId);
        if (session is null) return;
        var choice = RelationshipDialogs.ChooseProjects(this, session, _store.ListProjects());
        if (choice is null) return;
        try
        {
            _store.SetSessionTitle(sessionId, choice.Value.Title);
            var ids = choice.Value.Projects.ToList();
            if (!string.IsNullOrWhiteSpace(choice.Value.NewProject))
                ids.Add(_store.AddProject(choice.Value.NewProject));
            _store.AssignSessionToProjects(sessionId, ids);
            _selectedSessionId = sessionId;
            RefreshAll();
            SetStatus($"세션의 장면 {session.CaptureCount}장을 프로젝트 {ids.Distinct().Count()}개에 연결했습니다.");
        }
        catch (ArgumentException ex) { MessageBox.Show(this, ex.Message); }
    }

    private async void Tick(object? sender, EventArgs e)
    {
        if (_sessionId is null) return;
        var window = ForegroundWindow.Current();
        if (window is null || window.ProcessName.Equals(OwnProcessName, StringComparison.OrdinalIgnoreCase))
        {
            if (!_excludedRun && _lastWindow != IntPtr.Zero) _store.RecordGap(_sessionId, "inactive_window");
            _excludedRun = true;
            _lastWindow = IntPtr.Zero;
            return;
        }
        var settings = _store.Settings;
        if (!settings.RecordingEnabled || settings.Paused) return;
        if ((settings.ExcludedProcesses ?? []).Contains(window.ProcessName, StringComparer.OrdinalIgnoreCase))
        {
            if (!_excludedRun) _store.RecordGap(_sessionId, "excluded_window");
            _excludedRun = true;
            SetStatus($"기록 중 · {window.ProcessName} 앱 제외됨. 설정에서 제외 목록을 확인하세요.");
            return;
        }
        if (CaptureExclusion.Matches(window, settings))
        {
            if (!_excludedRun) _store.RecordGap(_sessionId, "excluded_window");
            _excludedRun = true;
            SetStatus("기록 중 · 현재 창 제외됨. 설정에서 제외 목록을 확인하세요.");
            return;
        }
        _excludedRun = false;
        var now = DateTimeOffset.UtcNow;
        var idle = IdleTime();
        string? trigger = null;
        if (window.Handle != _lastWindow)
        {
            _lastWindow = window.Handle;
            _wasIdle = false;
            trigger = "창 전환";
        }
        else if (now >= _clickDue && _clickWindow == window.Handle)
        {
            _clickDue = DateTimeOffset.MaxValue;
            trigger = "클릭 후 변화";
        }
        else if (idle >= TimeSpan.FromSeconds(4) && !_wasIdle)
        {
            _wasIdle = true;
            trigger = "입력 정지";
        }
        else if (idle < TimeSpan.FromSeconds(4)) _wasIdle = false;
        if (trigger is null && idle >= TimeSpan.FromSeconds(30) && now - _lastCaptureAt >= TimeSpan.FromSeconds(30))
            trigger = "유휴 확인";
        if (trigger is null) return;
        if (_capturing)
        {
            _store.RecordGap(_sessionId, "capture_busy: " + trigger);
            GapText.Text = "최근 기록 공백: " + DateTime.Now.ToString("g") + " · 캡처 처리 중 후보 누락 (" + trigger + ")";
            return;
        }
        var task = CaptureAsync(window, trigger);
        _captureTask = task;
        try { await task; }
        finally { if (ReferenceEquals(_captureTask, task)) _captureTask = null; }
    }

    private static string GetOwnProcessName()
    {
        using var process = Process.GetCurrentProcess();
        return process.ProcessName;
    }

    private static TimeSpan IdleTime()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        var elapsed = unchecked((uint)Environment.TickCount - info.Time);
        return TimeSpan.FromMilliseconds(elapsed);
    }

    private async Task CaptureAsync(WindowInfo window, string trigger)
    {
        if (_sessionId is null || _capturing) return;
        var session = _sessionId;
        var epoch = _recordingEpoch;
        _capturing = true;
        try
        {
            var settings = _store.Settings;
            var used = await Task.Run(() =>
            {
                var size = _store.UsedBytes();
                if (size >= settings.CleanupStartBytes)
                {
                    _store.CleanupExpired(settings.CleanupStartBytes);
                    size = _store.UsedBytes();
                }
                return size;
            });
            if (epoch != _recordingEpoch) return;
            if (used >= settings.HardCapBytes)
            {
                PauseForFailure("최대 용량에 도달했습니다. 설정을 늘리거나 자료를 직접 정리하세요.", "quota_reached");
                return;
            }
            var png = await Task.Run(() => _capturer.CapturePngAsync(window.Handle, CancellationToken.None));
            var identity = await Task.Run(() => WgcCapture.PixelIdentity(png));
            if (epoch != _recordingEpoch) return;
            if (trigger == "클릭 후 변화" && _lastPixels.TryGetValue(window.Handle, out var previous) && previous == identity.PixelHash)
                return;
            var latest = _store.Settings;
            var currentWindow = ForegroundWindow.Current();
            if (epoch != _recordingEpoch || !latest.RecordingEnabled || latest.Paused
                || !CaptureExclusion.CanSave(window, currentWindow, latest)) return;
            var saved = await Task.Run<(bool? Success, long? Id)>(() =>
            {
                if (_store.UsedBytes() + png.Length >= settings.HardCapBytes)
                {
                    _store.CleanupExpired(settings.CleanupStartBytes);
                    if (_store.UsedBytes() + png.Length >= settings.HardCapBytes) return (false, null);
                }
                // The title and foreground window may change while quota cleanup runs.
                var saveWindow = ForegroundWindow.Current();
                var saveSettings = _store.Settings;
                if (!saveSettings.RecordingEnabled || saveSettings.Paused
                    || !CaptureExclusion.CanSave(window, saveWindow, saveSettings)) return (null, null);
                var row = _store.SaveCapture(session, saveWindow!, trigger, png, identity);
                return (true, row.Id);
            });
            if (saved.Success is null) return;
            if (saved.Success == false)
            {
                if (epoch != _recordingEpoch) return;
                PauseForFailure("새 장면을 저장할 용량이 부족합니다.", "quota_reached");
                return;
            }
            _lastPixels[window.Handle] = identity.PixelHash;
            _lastCaptureAt = DateTimeOffset.UtcNow;
            if (saved.Id is long capturedId && epoch == _recordingEpoch
                && _store.Settings is { RecordingEnabled: true, Paused: false })
                CheckRepeatAlert(capturedId);
            SetStatus("기록 중 · 마지막 장면 " + DateTime.Now.ToString("HH:mm:ss") + " · " + trigger);
            if (IsActive) RefreshAll();
            else _captureViewDirty = true;
        }
        catch (Exception ex) when (ex is COMException or TimeoutException or InvalidOperationException or NotSupportedException)
        {
            PauseForFailure("이 창을 캡처할 수 없습니다: " + ex.Message, "capture_failed");
        }
        catch (Exception ex) when (ex is IOException or SqliteException)
        {
            PauseForFailure("저장에 실패해 기록을 멈췄습니다: " + ex.Message, "storage_failed");
        }
        catch (Exception ex)
        {
            PauseForFailure("기록에 실패해 촬영을 멈췄습니다: " + ex.Message, "capture_failed");
        }
        finally { _capturing = false; }
    }

    private void PauseForFailure(string message, string reason)
    {
        _timer.Stop();
        _store.Settings = _store.Settings with { Paused = true };
        _store.RecordGap(_sessionId, reason);
        SetStatus(message);
        RefreshAll();
    }

    private void SetStatus(string message) => StatusText.Text = message;

    private void CheckRepeatAlert(long captureId)
    {
        try
        {
            var settings = _store.Settings;
            var groupId = _store.SimilarityGroupForCapture(captureId);
            var count = groupId is null ? 0 : _store.SimilarityGroupSize(groupId.Value);
            if (!_repeatAlerts.ShouldNotify(groupId, count, settings.RepeatAlertCount, settings.RepeatAlertEnabled)) return;
            var first = _store.ListSimilarityMembers(groupId.GetValueOrDefault()).FirstOrDefault();
            var since = first is null ? "" : DateTimeOffset.Parse(first.CapturedAt).LocalDateTime.ToString("HH:mm");
            RepeatAlertText.Text = $"같은 화면이 {_repeatAlerts.CurrentThreshold}회 연속 기록됐습니다({since}부터). 계속 기록할까요, 일시정지할까요? 지금까지의 장면은 지워지지 않습니다.";
            SuppressRepeatCheck.IsChecked = false;
            RepeatAlertBanner.Visibility = Visibility.Visible;
            FlashWindow(new WindowInteropHelper(this).Handle, true);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidOperationException)
        {
            // An optional alert must not turn a successfully stored capture into a recording failure.
            SetStatus("장면은 저장됐지만 반복 알림을 계산하지 못했습니다. 다음 기록에서 다시 시도합니다.");
        }
    }

    private void ContinueRepeatClicked(object sender, RoutedEventArgs e)
    {
        _repeatAlerts.Continue(SuppressRepeatCheck.IsChecked == true);
        RepeatAlertBanner.Visibility = Visibility.Collapsed;
    }

    private void PauseRepeatClicked(object sender, RoutedEventArgs e)
    {
        _repeatAlerts.Continue(SuppressRepeatCheck.IsChecked == true);
        _store.Settings = _store.Settings with { Paused = true };
        _store.RecordGap(_sessionId, "repeat_paused");
        _recordingEpoch++;
        _timer.Stop();
        RepeatAlertBanner.Visibility = Visibility.Collapsed;
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        var settings = _store.Settings;
        _recordingActive = settings.RecordingEnabled && !settings.Paused;
        if (_recordingActive)
        {
            if (!_mouseHook.Start()) SetStatus("기록은 켜져 있지만 마우스 클릭 감지를 시작하지 못했습니다.");
        }
        else
        {
            _mouseHook.Stop();
            _clickWindow = IntPtr.Zero;
            _clickDue = DateTimeOffset.MaxValue;
        }
        SideStatus.Text = !settings.RecordingEnabled ? "꺼짐" : settings.Paused ? "일시정지" : "기록 중";
        HeroStatus.Text = !settings.RecordingEnabled ? "● 기록 꺼짐" : settings.Paused ? "● 일시정지" : "● 기록 중";
        HeroStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(!settings.RecordingEnabled ? "#687289" : settings.Paused ? "#B87324" : "#19846B"));
        StartButton.IsEnabled = !_stopping && (!settings.RecordingEnabled || settings.Paused);
        PauseButton.IsEnabled = !_stopping && settings.RecordingEnabled;
        PauseButton.Content = settings.Paused ? "재개" : "일시정지";
        StopButton.IsEnabled = !_stopping && settings.RecordingEnabled;
        if (!settings.RecordingEnabled) SetStatus("기록이 꺼져 있습니다. 기록 시작을 누르면 활성 창만 촬영합니다.");
        else if (settings.Paused && !StatusText.Text.Contains("실패") && !StatusText.Text.Contains("용량")
                 && !StatusText.Text.Contains("캡처할 수")) SetStatus("일시정지 중입니다.");
    }

    private void RefreshAll()
    {
        _captureViewDirty = false;
        var currentId = (TimelineList.SelectedItem as CaptureRow)?.Id;
        var currentBundleId = (BundleList.SelectedItem as CaptureRow)?.Id;
        _refreshing = true;
        var sessions = _store.ListSessions();
        SessionEmptyText.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _selectedSessionId ??= _sessionId ?? sessions.FirstOrDefault()?.Id;
        SessionList.ItemsSource = sessions;
        var selectedSession = sessions.FirstOrDefault(s => s.Id == _selectedSessionId);
        SessionList.SelectedItem = SessionGalleryPanel.Visibility == Visibility.Visible ? selectedSession : null;
        SessionHeading.Text = selectedSession?.DisplayTitle ?? "기록 세션";
        SessionTimeText.Text = selectedSession?.TimeRange ?? "";
        SessionTitleEdit.Text = selectedSession?.DisplayTitle ?? "";
        DeleteSessionButton.IsEnabled = selectedSession is not null && selectedSession.Id != _sessionId;
        var totalCaptures = _selectedSessionId is string selectedSid ? _store.CountCapturesForSession(selectedSid) : 0;
        if (_galleryPage > 0 && _galleryPage * GalleryPageSize >= totalCaptures)
            _galleryPage = Math.Max(0, (totalCaptures - 1) / GalleryPageSize);
        _rows = _selectedSessionId is string sid
            ? _store.DecorateSimilarity(_store.ListCapturesForSessionPage(sid, GalleryPageSize, _galleryPage * GalleryPageSize)) : [];
        var visible = _rows.Where(row => row.SimilarityGroupId is null || row.IsSimilarityRepresentative
            || (!_rows.Any(other => other.SimilarityGroupId == row.SimilarityGroupId && other.IsSimilarityRepresentative)
                && _rows.First(other => other.SimilarityGroupId == row.SimilarityGroupId).Id == row.Id))
            .Select(row => row.SimilarityGroupId is long groupId && groupId == _expandedSimilarityGroup
                ? row with { IsSimilarityExpanded = true, SimilarityMembers = _store.ListSimilarityMembers(groupId) }
                : row).ToList();
        TimelineList.ItemsSource = visible;
        CountText.Text = $"{totalCaptures}건 · {(_rows.Count == 0 ? 0 : _galleryPage * GalleryPageSize + 1)}–{_galleryPage * GalleryPageSize + _rows.Count} 표시";
        PreviousGalleryPageButton.IsEnabled = _galleryPage > 0;
        NextGalleryPageButton.IsEnabled = (_galleryPage + 1) * GalleryPageSize < totalCaptures;
        UpdateSessionIndexUi();
        HeroCount.Text = totalCaptures + "장";
        HeroSessions.Text = sessions.Count + "개";
        var gap = _store.LatestGap();
        GapText.Text = gap is null ? "" : "최근 기록 공백: " + DateTimeOffset.Parse(gap.At).LocalDateTime.ToString("g") + " · " + gap.Reason;
        if (currentId is not null) TimelineList.SelectedItem = visible.FirstOrDefault(row => row.Id == currentId);
        var projects = _store.ListProjects();
        var projectCards = _store.ListProjectCards();
        ProjectEmptyText.Visibility = projectCards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _selectedProjectId ??= projects.FirstOrDefault()?.Id;
        ProjectList.ItemsSource = projectCards;
        ProjectList.SelectedItem = null;
        ProjectHeading.Text = projects.FirstOrDefault(p => p.Id == _selectedProjectId)?.Name ?? "프로젝트";
        _contents = _store.ListContents();
        var projectContents = _contents.Where(c => c.ProjectId == _selectedProjectId).ToList();
        var projectScenes = _selectedProjectId is long currentProject ? _store.ListProjectCaptures(currentProject) : [];
        ProjectOnlyList.ItemsSource = projectScenes;
        ProjectOnlyCount.Text = $"프로젝트에 보관된 장면들 · {projectScenes.Count}";
        if (_selectedContentId is null || projectContents.All(c => c.Id != _selectedContentId))
            _selectedContentId = projectContents.FirstOrDefault()?.Id;
        ContentList.ItemsSource = projectContents;
        var selectedContent = projectContents.FirstOrDefault(c => c.Id == _selectedContentId);
        ContentList.SelectedItem = _contentDetailOpen ? selectedContent : null;
        ContentDetailHeading.Text = selectedContent?.Title ?? "콘텐츠";
        var refineHistory = selectedContent is null ? null : _store.RefineHistoryForContent(selectedContent.Id);
        RefineRerunButton.Visibility = refineHistory is null ? Visibility.Collapsed : Visibility.Visible;
        RefineHistoryText.Text = refineHistory is null ? "" : FormatRefineHistory(refineHistory, selectedContent!.CaptureCount);
        var editable = selectedContent is not null && selectedContent.PublicationId is null;
        ContentCaptionText.IsReadOnly = !editable;
        MoveUpButton.IsEnabled = editable;
        MoveDownButton.IsEnabled = editable;
        RemoveButton.IsEnabled = editable;
        PublishButton.IsEnabled = editable;
        _selectedRows = _selectedContentId is long id ? _store.ListContentCaptures(id) : [];
        BundleList.ItemsSource = _selectedRows;
        if (currentBundleId is not null)
            BundleList.SelectedItem = _selectedRows.FirstOrDefault(row => row.Id == currentBundleId);
        ContentCaptionText.Text = (BundleList.SelectedItem as CaptureRow)?.Caption ?? "";
        ContentContextText.Text = _selectedContentId is null ? "프로젝트와 콘텐츠를 선택하세요." :
            $"{projects.FirstOrDefault(p => p.Id == _selectedProjectId)?.Name} / {projectContents.FirstOrDefault(c => c.Id == _selectedContentId)?.Title} · {_selectedRows.Count}장";
        _publications = _store.ListPublications();
        FilterPublications();
        var settings = _store.Settings;
        var usedGb = _store.UsedBytes() / (double)(1L << 30);
        StorageText.Text = $"자료 사용량: {usedGb:0.00} GB  ·  삭제 시작 {settings.CleanupStartBytes / (double)(1L << 30):0.##} GB  ·  최대 {settings.HardCapBytes / (double)(1L << 30):0.##} GB";
        HeroStorage.Text = $"{usedGb:0.00} GB";
        var cleanupCandidates = _store.ListCleanupCandidates(settings.CleanupCandidateDays);
        CleanupCandidateList.ItemsSource = cleanupCandidates;
        var overStart = _store.UsedBytes() > settings.CleanupStartBytes;
        CleanupCandidateNotice.Text = cleanupCandidates.Count == 0
            ? $"기준 {settings.CleanupCandidateDays}일에 해당하는 세션이 없습니다."
            : $"정리 후보 {cleanupCandidates.Count}개 · 자동 삭제하지 않습니다.";
        if (overStart && cleanupCandidates.Count > 0)
            CleanupCandidateNotice.Text += " 만료 원본 정리 후에도 삭제 시작 용량을 넘으면 이 목록을 확인하세요.";
        CleanupTimelineNotice.Visibility = overStart && cleanupCandidates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CleanupTimelineLink.Visibility = CleanupTimelineNotice.Visibility;
        CleanupTimelineNotice.Text = "삭제 시작 용량을 넘었습니다. 오래된 미분류 세션을 확인할 수 있습니다.";
        RefreshDetailRelations();
        _refreshing = false;
        RefreshStatus();
    }

    private void SessionSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || SessionList.SelectedItem is not SessionRow row) return;
        _selectedSessionId = row.Id;
        _galleryPage = 0;
        RefreshAll();
        SessionCardsPanel.Visibility = Visibility.Collapsed;
        SessionGalleryPanel.Visibility = Visibility.Visible;
        TimelineIntroPanel.Visibility = Visibility.Collapsed;
        TimelineHeroPanel.Visibility = Visibility.Collapsed;
        TimelineStatsPanel.Visibility = Visibility.Collapsed;
        AnimateEntrance(SessionGalleryPanel);
    }

    private void SessionBackClicked(object sender, RoutedEventArgs e)
    {
        CloseDetail();
        SessionList.SelectedItem = null;
        SessionGalleryPanel.Visibility = Visibility.Collapsed;
        SessionCardsPanel.Visibility = Visibility.Visible;
        TimelineIntroPanel.Visibility = Visibility.Visible;
        TimelineHeroPanel.Visibility = Visibility.Visible;
        TimelineStatsPanel.Visibility = Visibility.Visible;
        AnimateEntrance(SessionCardsPanel);
    }

    private void PreviousGalleryPageClicked(object sender, RoutedEventArgs e)
    {
        if (_galleryPage == 0) return;
        _galleryPage--;
        RefreshAll();
    }

    private void NextGalleryPageClicked(object sender, RoutedEventArgs e)
    {
        _galleryPage++;
        RefreshAll();
    }

    private void SaveSessionTitleClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedSessionId is null) return;
        try { _store.SetSessionTitle(_selectedSessionId, SessionTitleEdit.Text); RefreshAll(); }
        catch (ArgumentException ex) { MessageBox.Show(this, ex.Message); }
    }

    private void AssignSessionProjectsClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedSessionId is not null) OfferSessionProjectAssignment(_selectedSessionId);
    }

    private void DeleteSessionClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedSessionId is not string sessionId || sessionId == _sessionId) return;
        if (_capturing)
        {
            MessageBox.Show(this, "현재 장면 저장이 끝난 뒤 다시 시도해 주세요.");
            return;
        }
        var session = _store.ListSessions().FirstOrDefault(s => s.Id == sessionId);
        if (session is null) return;
        var eventCount = _store.CountDevEvents(sessionId);
        var message = $"'{session.DisplayTitle}' 세션과 장면 {session.CaptureCount}장, 개발 사건 {eventCount}건을 삭제할까요?\n\n" +
            "이 장면들의 프로젝트·콘텐츠 연결도 제거됩니다. 다른 세션에서 쓰는 동일 원본은 유지되며, 사용 기록의 제목과 링크는 남습니다.";
        if (MessageBox.Show(this, message, "세션 삭제", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        try
        {
            var removed = _store.DeleteSession(sessionId);
            _selectedSessionId = null;
            SessionBackClicked(sender, e);
            RefreshAll();
            SetStatus($"세션과 장면 {removed}장을 삭제했습니다.");
        }
        catch (Exception ex) when (ex is IOException or SqliteException)
        {
            MessageBox.Show(this, "세션 삭제에 실패했습니다: " + ex.Message);
        }
    }

    private async Task<object> HandleDevEventAsync(DevEventRequest request)
    {
        var session = await Dispatcher.InvokeAsync(() =>
            DevEventInputGate.AcceptedSession(_store, _sessionId, _stopping, ref _eventInputPausedReported));
        if (session is null) return new { ok = false, error = "Recording is stopped or paused." };
        var suppressed = await Dispatcher.InvokeAsync(() =>
        {
            var foreground = ForegroundWindow.Current();
            var settings = _store.Settings;
            return foreground is not null &&
                ((settings.ExcludedProcesses ?? []).Contains(foreground.ProcessName, StringComparer.OrdinalIgnoreCase) ||
                 CaptureExclusion.Matches(foreground, settings));
        });
        if (suppressed && request.Command != "result")
            return new { ok = false, error = "Excluded window: only numeric results are accepted." };

        return await Task.Run<object>(() => request.Command switch
        {
            "open" => new { ok = true, id = _store.OpenDevEvent(session, request.Title!, request.Kind!, request.Author!) },
            "entry" => new { ok = true, id = _store.AddDevEventEntry(session, request.EventId!, request.EntryType!,
                request.Assertion!, request.Author!, request.Body!, request.Outcome) },
            "result" => new { ok = true, id = _store.ReportDevRun(session, request.EventId!, request.Kind!,
                suppressed ? "제외 창에서 보고된 결과" : request.Label!, request.Outcome!, request.Author!, DateTimeOffset.Parse(request.StartedAt!),
                DateTimeOffset.Parse(request.EndedAt!), request.Passed, request.Failed, request.Skipped, suppressed ? null : request.VcsRef, suppressed) },
            "link" => SuggestLink(),
            _ => throw new ArgumentException("Unknown command.")
        });

        object SuggestLink()
        {
            _store.SuggestDevEvidence(session, request.EventId!, request.EvidenceKind!, request.EvidenceId!,
                request.Role!, request.Author!);
            return new { ok = true };
        }
    }

    private void DevEventsClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedSessionId is not null)
        {
            var window = new DevEventsWindow(this, _store, _selectedSessionId);
            window.ShowDialog();
            if (window.RefineEventId is string eventId)
                OpenRefine("dev_event", eventId, _store.RefineInputIds("dev_event", eventId),
                    window.RefineEventTitle + " · 사건 흐름", null, null);
        }
    }

    private void ProjectSceneSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || _selectedProjectId is not long projectId ||
            ProjectOnlyList.SelectedItem is not ProjectCaptureRow capture) return;
        var relations = _store.ListContentRelations(projectId, capture.Id);
        var selected = RelationshipDialogs.ChooseContents(this, capture, relations);
        if (selected is not null)
        {
            try
            {
                foreach (var content in relations.Where(c => c.CanEdit))
                {
                    if (selected.Contains(content.Id) && !content.ContainsCapture)
                        _store.AddCaptureToContent(content.Id, capture.Id);
                    else if (!selected.Contains(content.Id) && content.ContainsCapture)
                        _store.RemoveCaptureFromContent(content.Id, capture.Id);
                }
                RefreshAll();
            }
            catch (InvalidOperationException ex) { MessageBox.Show(this, ex.Message); RefreshAll(); }
        }
        ProjectOnlyList.SelectedItem = null;
    }

    private void ProjectSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || ProjectList.SelectedItem is not ProjectCardRow row) return;
        _selectedProjectId = row.Id;
        _selectedContentId = null;
        _contentDetailOpen = false;
        ProjectLandingPanel.Visibility = Visibility.Collapsed;
        ContentWorkspacePanel.Visibility = Visibility.Visible;
        ApplyContentView();
        RefreshAll();
        UpdateNavigation();
        AnimateEntrance(ContentWorkspacePanel);
    }

    private void ContentBackClicked(object sender, RoutedEventArgs e)
    {
        _contentDetailOpen = false;
        ContentWorkspacePanel.Visibility = Visibility.Collapsed;
        ProjectLandingPanel.Visibility = Visibility.Visible;
        ApplyContentView();
        UpdateNavigation();
        AnimateEntrance(ProjectLandingPanel);
    }

    private void ContentDetailBackClicked(object sender, RoutedEventArgs e)
    {
        _contentDetailOpen = false;
        ApplyContentView();
        RefreshAll();
        UpdateNavigation();
        AnimateEntrance(ContentWorkspacePanel);
    }

    private void ApplyContentView()
    {
        ProjectOverviewPanel.Visibility = _contentDetailOpen ? Visibility.Collapsed : Visibility.Visible;
        ContentDetailHeader.Visibility = _contentDetailOpen ? Visibility.Visible : Visibility.Collapsed;
        BundleList.Visibility = _contentDetailOpen ? Visibility.Visible : Visibility.Collapsed;
        ContentEditorSurface.Visibility = _contentDetailOpen ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceMainColumn.Width = _contentDetailOpen ? new GridLength(3, GridUnitType.Star) : new GridLength(1, GridUnitType.Star);
        WorkspaceEditorColumn.Width = _contentDetailOpen ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        WorkspaceMainSurface.Margin = _contentDetailOpen ? new Thickness(0, 0, 12, 0) : new Thickness(0);
    }

    private void PagesSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != Pages || TimelineNav is null || ProjectLandingPanel is null) return;
        if (Pages.SelectedIndex != 0) CloseDetail();
        if (Pages.SelectedIndex == 1)
        {
            _contentDetailOpen = false;
            ContentWorkspacePanel.Visibility = Visibility.Collapsed;
            ProjectLandingPanel.Visibility = Visibility.Visible;
            ApplyContentView();
        }
        UpdateNavigation();
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        Pages.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = easing });
        Pages.RenderTransform = new TranslateTransform();
        ((TranslateTransform)Pages.RenderTransform).BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = easing });
    }

    private void NavigateClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string index } && int.TryParse(index, out var page)) Pages.SelectedIndex = page;
    }

    private static void AnimateEntrance(FrameworkElement panel)
    {
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        panel.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = easing });
        panel.RenderTransform = new TranslateTransform();
        ((TranslateTransform)panel.RenderTransform).BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = easing });
    }

    private void UpdateNavigation()
    {
        var nav = new[] { TimelineNav, BundleNav, PublishedNav, SettingsNav };
        var labels = new[] { "타임라인", "콘텐츠 묶음", "사용 기록", "설정" };
        for (var i = 0; i < nav.Length; i++)
        {
            var active = i == Pages.SelectedIndex;
            nav[i].Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(active ? "#2B3452" : "#151B2B"));
            nav[i].Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(active ? "#FFFFFF" : "#AEB8CC"));
        }
        var path = "DevMemoir / " + labels[Math.Clamp(Pages.SelectedIndex, 0, labels.Length - 1)];
        if (Pages.SelectedIndex == 1 && ContentWorkspacePanel.Visibility == Visibility.Visible)
        {
            path += " / " + ProjectHeading.Text;
            if (_contentDetailOpen) path += " / " + ContentDetailHeading.Text;
        }
        HeaderPath.Text = path;
    }

    private void ContentSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || ContentList.SelectedItem is not ContentRow row) return;
        _selectedContentId = row.Id;
        _contentDetailOpen = true;
        ApplyContentView();
        RefreshAll();
        UpdateNavigation();
        AnimateEntrance(ContentWorkspacePanel);
    }

    private void CreateProjectClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            _selectedProjectId = _store.AddProject(NewProjectName.Text);
            _selectedContentId = null;
            _contentDetailOpen = false;
            NewProjectName.Clear();
            ProjectLandingPanel.Visibility = Visibility.Collapsed;
            ContentWorkspacePanel.Visibility = Visibility.Visible;
            ApplyContentView();
            RefreshAll();
            UpdateNavigation();
            AnimateEntrance(ContentWorkspacePanel);
        }
        catch (ArgumentException ex) { MessageBox.Show(ex.Message); }
    }

    private void CreateContentClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedProjectId is not long projectId) { MessageBox.Show("프로젝트를 먼저 선택해 주세요."); return; }
        try
        {
            _selectedContentId = _store.AddContent(projectId, NewContentTitle.Text);
            NewContentTitle.Clear();
            _contentDetailOpen = true;
            ApplyContentView();
            RefreshAll();
            UpdateNavigation();
            AnimateEntrance(ContentWorkspacePanel);
        }
        catch (ArgumentException ex) { MessageBox.Show(ex.Message); }
    }

    private void TimelineSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var row = TimelineList.SelectedItem as CaptureRow;
        if (_refreshing) return;
        OpenCaptureDetail(row);
    }

    private void ToggleSimilarityClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: long groupId }) return;
        _expandedSimilarityGroup = _expandedSimilarityGroup == groupId ? null : groupId;
        RefreshAll();
        e.Handled = true;
    }

    private void ShowSimilarityMemberClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CaptureRow row }) return;
        OpenCaptureDetail(row);
        e.Handled = true;
    }

    private void ShowSimilarityGroupClicked(object sender, RoutedEventArgs e)
    {
        if (_detailRow?.SimilarityGroupId is not long groupId) return;
        _expandedSimilarityGroup = groupId;
        HideDetail();
        RefreshAll();
    }

    private void SetSimilarityRepresentativeClicked(object sender, RoutedEventArgs e)
    {
        if (_detailRow?.SimilarityGroupId is not long groupId) return;
        _store.SetSimilarityRepresentative(groupId, _detailRow.Id);
        _expandedSimilarityGroup = groupId;
        RefreshAll();
    }

    private void SplitSimilarityClicked(object sender, RoutedEventArgs e)
    {
        if (_detailRow?.SimilarityGroupId is not long groupId) return;
        _store.SplitSimilarity(groupId, _detailRow.Id);
        CloseDetail();
        RefreshAll();
    }

    private void UngroupSimilarityClicked(object sender, RoutedEventArgs e)
    {
        if (_detailRow?.SimilarityGroupId is not long groupId) return;
        _store.UngroupSimilarity(groupId);
        _expandedSimilarityGroup = null;
        CloseDetail();
        RefreshAll();
    }

    private void OpenCaptureDetail(CaptureRow? row)
    {
        if (!_refreshing && row?.Id != _detailCaptureId) _detailProjectId = null;
        _detailRow = row;
        _detailCaptureId = row?.Id;
        DetailTitle.Text = row?.WindowTitle ?? "장면을 선택하세요.";
        DetailMeta.Text = row is null ? "" : $"{row.AppName} · {row.Trigger} · {DateTimeOffset.Parse(row.CapturedAt).LocalDateTime:g}";
        CaptionText.Text = row?.Caption ?? "";
        DetailImage.Source = row is null ? null : LoadImage(row.PayloadPath);
        DetailSimilarityPanel.Visibility = row?.SimilarityGroupId is null ? Visibility.Collapsed : Visibility.Visible;
        DetailSimilarityLink.Content = row?.SimilarityGroupId is null ? "" : $"유사 장면 {row.SimilarityCount}개 · 묶음 펼치기";
        if (!_refreshing)
        {
            if (row is null) HideDetail();
            else ShowDetail();
        }
        if (!_refreshing) RefreshDetailRelations();
    }

    private void ShowDetail()
    {
        if (DetailSidebar.Visibility == Visibility.Visible) return;
        DetailScrim.Visibility = Visibility.Visible;
        DetailSidebar.Visibility = Visibility.Visible;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        DetailScrim.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        DetailSidebar.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(210)));
        DetailSidebar.RenderTransform = new TranslateTransform();
        ((TranslateTransform)DetailSidebar.RenderTransform).BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(35, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
    }

    private void HideDetail()
    {
        DetailScrim.Visibility = Visibility.Collapsed;
        DetailSidebar.Visibility = Visibility.Collapsed;
    }

    private void CloseDetail()
    {
        HideDetail();
        _detailRow = null;
        TimelineList.SelectedItem = null;
    }

    private void CloseDetailClicked(object sender, RoutedEventArgs e) => CloseDetail();
    private void CloseDetailScrim(object sender, MouseButtonEventArgs e) => CloseDetail();

    private void RefreshDetailRelations()
    {
        var captureId = _detailRow?.Id;
        if (captureId is null)
        {
            DetailProjectList.ItemsSource = null;
            DetailContentList.ItemsSource = null;
            DetailContentPanel.Visibility = Visibility.Collapsed;
            DetailProjectPanel.Visibility = Visibility.Visible;
            return;
        }
        var oldRefreshing = _refreshing;
        _refreshing = true;
        var projects = _store.ListProjectRelations(captureId.Value);
        DetailProjectList.ItemsSource = projects;
        if (_detailProjectId is long projectId && projects.FirstOrDefault(p => p.Id == projectId) is ProjectRelationRow relation)
        {
            DetailProjectPanel.Visibility = Visibility.Collapsed;
            DetailContentPanel.Visibility = Visibility.Visible;
            DetailRelationProjectName.Text = relation.Name;
            DetailRelationState.Text = relation.State;
            DetailProjectStoreButton.Content = relation.Direct ? "프로젝트 보관 해제" : "프로젝트에만 보관";
            DetailContentList.ItemsSource = _store.ListContentRelations(projectId, captureId.Value);
        }
        else
        {
            _detailProjectId = null;
            DetailProjectPanel.Visibility = Visibility.Visible;
            DetailContentPanel.Visibility = Visibility.Collapsed;
        }
        _refreshing = oldRefreshing;
    }

    private void DetailProjectSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || DetailProjectList.SelectedItem is not ProjectRelationRow row) return;
        _detailProjectId = row.Id;
        RefreshDetailRelations();
    }

    private void DetailRelationBackClicked(object sender, RoutedEventArgs e)
    {
        _detailProjectId = null;
        RefreshDetailRelations();
    }

    private void CreateDetailProjectClicked(object sender, RoutedEventArgs e)
    {
        if (_detailRow is null) return;
        try
        {
            _detailProjectId = _store.AddProject(DetailNewProjectName.Text);
            DetailNewProjectName.Clear();
            RefreshAll();
        }
        catch (ArgumentException ex) { MessageBox.Show(ex.Message); }
    }

    private void ToggleProjectCaptureClicked(object sender, RoutedEventArgs e)
    {
        if (_detailProjectId is not long projectId || _detailRow is not CaptureRow capture) return;
        var relation = _store.ListProjectRelations(capture.Id).FirstOrDefault(p => p.Id == projectId);
        if (relation is null) return;
        _store.SetProjectCapture(projectId, capture.Id, !relation.Direct);
        RefreshAll();
    }

    private void ToggleContentCaptureClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ContentRelationRow content }
            || _detailRow is not CaptureRow capture || content.Published) return;
        if (content.ContainsCapture) _store.RemoveCaptureFromContent(content.Id, capture.Id);
        else _store.AddCaptureToContent(content.Id, capture.Id);
        RefreshAll();
    }

    private void BundleSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        ContentCaptionText.Text = (BundleList.SelectedItem as CaptureRow)?.Caption ?? "";
    }

    private static BitmapImage? LoadImage(string? path)
    {
        if (path is null || !File.Exists(path)) return null;
        using var file = File.OpenRead(path);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = file;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private CaptureRow? ActiveCapture() => Pages.SelectedIndex == 1
        ? BundleList.SelectedItem as CaptureRow : _detailRow;

    private void CaptionChanged(object sender, TextChangedEventArgs e)
    {
        if (_refreshing || _loading) return;
        if (_detailRow is not CaptureRow row) return;
        _store.SetCaption(row.Id, CaptionText.Text);
    }

    private void SelectCaptureClicked(object sender, RoutedEventArgs e)
    {
        if (_detailRow is not CaptureRow row) return;
        if (_selectedContentId is null)
        {
            _selectedProjectId = _store.AddProject("미분류");
            _selectedContentId = _store.AddContent(_selectedProjectId.Value, "첫 콘텐츠");
        }
        try { _store.AddCaptureToContent(_selectedContentId.Value, row.Id); }
        catch (InvalidOperationException ex) { MessageBox.Show(ex.Message); return; }
        RefreshAll();
        SetStatus("선택한 콘텐츠에 장면을 추가했습니다.");
    }

    private void ContentCaptionChanged(object sender, TextChangedEventArgs e)
    {
        if (_refreshing || _loading) return;
        if (_selectedContentId is not long contentId || BundleList.SelectedItem is not CaptureRow row) return;
        _store.SetContentCaption(contentId, row.Id, ContentCaptionText.Text);
    }

    private void CopyImageClicked(object sender, RoutedEventArgs e)
    {
        var row = ActiveCapture();
        var bitmap = LoadImage(row?.PayloadPath);
        if (bitmap is null) { MessageBox.Show("복사할 이미지가 없습니다."); return; }
        Clipboard.SetImage(bitmap);
        SetStatus("이미지를 복사했습니다. 게시물 편집기에서 Ctrl+V를 누르세요.");
    }

    private void CopyCaptionClicked(object sender, RoutedEventArgs e)
    {
        var row = ActiveCapture();
        if (row is null) return;
        var caption = Pages.SelectedIndex == 0 ? CaptionText.Text : ContentCaptionText.Text;
        if (string.IsNullOrWhiteSpace(caption)) { MessageBox.Show("캡션을 먼저 입력해 주세요."); return; }
        Clipboard.SetText(caption);
        SetStatus("캡션을 복사했습니다.");
    }

    private void ExcludeAppClicked(object sender, RoutedEventArgs e)
    {
        if (_detailRow is not CaptureRow row) return;
        var settings = _store.Settings;
        _store.Settings = settings with { ExcludedProcesses = (settings.ExcludedProcesses ?? []).Append(row.AppName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() };
        ExcludedAppsText.Text = string.Join(", ", _store.Settings.ExcludedProcesses);
        SetStatus(row.AppName + " 앱을 이후 촬영에서 제외했습니다.");
    }

    private void ExcludeWindowClicked(object sender, RoutedEventArgs e)
    {
        if (_detailRow is not CaptureRow row) return;
        var settings = _store.Settings;
        _store.Settings = settings with { ExcludedWindowTitles = (settings.ExcludedWindowTitles ?? []).Append(row.WindowTitle).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() };
        ExcludedWindowsText.Text = string.Join(Environment.NewLine, _store.Settings.ExcludedWindowTitles);
        SetStatus("이 창 제목을 이후 촬영에서 제외했습니다.");
    }

    private void DeleteCaptureClicked(object sender, RoutedEventArgs e)
    {
        if (_detailRow is not CaptureRow row) return;
        if (MessageBox.Show("이 장면을 삭제할까요? 사용 기록의 링크와 제목은 유지됩니다. 이미 내보낸 사본은 별도로 남습니다.", "삭제 확인",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _store.DeleteCapture(row.Id);
        CloseDetail();
        RefreshAll();
    }

    private void MoveUpClicked(object sender, RoutedEventArgs e) => MoveSelected(-1);
    private void MoveDownClicked(object sender, RoutedEventArgs e) => MoveSelected(1);
    private void MoveSelected(int direction)
    {
        if (BundleList.SelectedItem is not CaptureRow row) return;
        if (_selectedContentId is not long contentId) return;
        var ids = _selectedRows.Select(x => x.Id).ToList();
        var i = ids.IndexOf(row.Id);
        var j = i + direction;
        if (j < 0 || j >= ids.Count) return;
        (ids[i], ids[j]) = (ids[j], ids[i]);
        _store.ReorderContent(contentId, ids);
        RefreshAll();
        BundleList.SelectedItem = (BundleList.ItemsSource as List<CaptureRow>)?.FirstOrDefault(x => x.Id == row.Id);
    }

    private void RemoveSelectedClicked(object sender, RoutedEventArgs e)
    {
        if (BundleList.SelectedItem is not CaptureRow row) return;
        if (_selectedContentId is not long contentId) return;
        _store.RemoveCaptureFromContent(contentId, row.Id);
        RefreshAll();
    }

    private void ExportClicked(object sender, RoutedEventArgs e)
    {
        var selected = _selectedContentId is long contentId ? _store.ListContentCaptures(contentId) : [];
        if (selected.Count == 0) { MessageBox.Show("묶음에 장면을 먼저 추가해 주세요."); return; }
        var appNameChoice = MessageBox.Show(
            "내보내기 목록에 앱 실행 파일 이름(appName)을 포함할까요?\n기본값은 제외입니다. 이미지 자체와 캡션은 그대로 내보냅니다.",
            "내보내기 옵션", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.No);
        if (appNameChoice == MessageBoxResult.Cancel) return;
        var parent = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DevMemoir Exports");
        try
        {
            var target = ContentExporter.Export(selected, parent,
                _store.ListProjects().FirstOrDefault(p => p.Id == _selectedProjectId)?.Name,
                (ContentList.SelectedItem as ContentRow)?.Title,
                includeAppName: appNameChoice == MessageBoxResult.Yes);
            MessageBox.Show("자료를 내보냈습니다:\n" + target);
        }
        catch (Exception ex) { MessageBox.Show("내보내기에 실패했습니다: " + ex.Message); }
    }

    private void PublishClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedContentId is not long contentId || _selectedRows.Count == 0 || PublicationDate.SelectedDate is null)
        {
            MessageBox.Show("장면이 있는 콘텐츠와 사용일을 선택해 주세요.");
            return;
        }
        try { _store.PublishContent(contentId, PublicationUrl.Text, PublicationKeywords.Text,
            DateOnly.FromDateTime(PublicationDate.SelectedDate.Value)); }
        catch (InvalidOperationException ex) { MessageBox.Show(ex.Message); return; }
        PublicationUrl.Clear(); PublicationKeywords.Clear();
        RefreshAll();
        Pages.SelectedIndex = 2;
        SetStatus("사용처를 추가했습니다. 원본은 사용일 후 1개월부터 용량 정책의 삭제 후보가 됩니다.");
    }

    private void PublicationSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _publications is null) return;
        FilterPublications();
    }

    private void FilterPublications()
    {
        var query = PublicationSearch?.Text ?? "";
        PublicationList.ItemsSource = _publications.Where(p =>
            (p.Title + " " + p.Url + " " + p.Keywords).Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void CopyPublicationLinkClicked(object sender, RoutedEventArgs e)
    {
        if (PublicationList.SelectedItem is not PublicationRow row || string.IsNullOrWhiteSpace(row.Url))
        {
            MessageBox.Show("링크가 있는 사용 기록을 선택해 주세요.");
            return;
        }
        Clipboard.SetText(row.Url);
        SetStatus("사용처 링크를 복사했습니다.");
    }

    private async void SaveSettingsClicked(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(CleanupStartText.Text, out var start) || !double.TryParse(HardCapText.Text, out var cap)
            || start <= 0 || cap <= start || cap > 100_000)
        {
            MessageBox.Show("0 < 삭제 시작 용량 < 최대 자료 용량으로 입력해 주세요.");
            return;
        }
        if (!int.TryParse(RepeatAlertCountText.Text, out var repeatCount) || repeatCount is < 3 or > 120
            || !double.TryParse(SimilarityThresholdText.Text, out var thresholdPercent)
            || !double.IsFinite(thresholdPercent) || thresholdPercent is < 0 or > 100)
        {
            MessageBox.Show("반복 횟수는 3–120, 유사 묶음 기준은 0–100%로 입력해 주세요.");
            return;
        }
        var old = _store.Settings;
        _store.Settings = old with
        {
            CleanupStartBytes = checked((long)(start * (1L << 30))),
            HardCapBytes = checked((long)(cap * (1L << 30))),
            ExcludedProcesses = ExcludedAppsText.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            ExcludedWindowTitles = ExcludedWindowsText.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            RepeatAlertEnabled = RepeatAlertEnabledCheck.IsChecked == true,
            RepeatAlertCount = repeatCount,
            SimilarityThreshold = thresholdPercent / 100
        };
        if (!(_store.Settings.RepeatAlertEnabled)) RepeatAlertBanner.Visibility = Visibility.Collapsed;
        if (Math.Abs(old.SimilarityThreshold - _store.Settings.SimilarityThreshold) > 0.000001)
        {
            SetStatus("유사 묶음을 다시 계산 중입니다.");
            try { await Task.Run(() => _store.RebuildAutomaticSimilarity(_fingerprintBackfillCancellation.Token)); }
            catch (Exception ex) { SetStatus("유사 묶음 재계산 실패: " + ex.Message); }
        }
        _store.CleanupExpired(_store.Settings.CleanupStartBytes);
        RefreshAll();
        if (_store.UsedBytes() >= _store.Settings.HardCapBytes)
        {
            PauseForFailure("최대 용량에 도달했습니다. 상한을 늘리거나 자료를 직접 정리하세요.", "quota_reached");
            return;
        }
        SetStatus("설정을 저장했습니다.");
    }

    private void CleanupClicked(object sender, RoutedEventArgs e)
    {
        var count = _store.CleanupExpired(_store.Settings.CleanupStartBytes);
        RefreshAll();
        SetStatus(count + "개 만료 원본을 정리했습니다. 사용 기록이 없는 원본은 유지했습니다.");
    }

    private void SessionIndexEnabledClicked(object sender, RoutedEventArgs e)
    {
        var settings = _store.Settings;
        if (SessionIndexEnabledCheck.IsChecked == true && !settings.SessionIndexEnabled)
        {
            var confirmation = SessionIndexNotice.EnableConfirmation(_store.SessionIndexPath, settings.SessionIndexIncludeProjectNames);
            if (MessageBox.Show(this, confirmation, "외부 도구용 세션 색인", MessageBoxButton.YesNo, MessageBoxImage.Information)
                != MessageBoxResult.Yes)
            {
                UpdateSessionIndexUi();
                return;
            }
        }
        _store.Settings = settings with { SessionIndexEnabled = SessionIndexEnabledCheck.IsChecked == true };
        UpdateSessionIndexUi();
        SetStatus(_store.Settings.SessionIndexEnabled ? "세션 색인을 켰습니다." : "세션 색인을 끄고 파일을 지웠습니다.");
    }

    private void SessionIndexNamesClicked(object sender, RoutedEventArgs e)
    {
        _store.Settings = _store.Settings with { SessionIndexIncludeProjectNames = SessionIndexNamesCheck.IsChecked == true };
        UpdateSessionIndexUi();
    }

    private void CopySessionIndexPathClicked(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(_store.SessionIndexPath);
        SetStatus("세션 색인 경로를 복사했습니다.");
    }

    private void UpdateSessionIndexUi()
    {
        var settings = _store.Settings;
        SessionIndexEnabledCheck.IsChecked = settings.SessionIndexEnabled;
        SessionIndexNamesCheck.IsChecked = settings.SessionIndexIncludeProjectNames;
        SessionIndexPathText.Text = "파일 위치: " + _store.SessionIndexPath;
        var status = _store.SessionIndexStatus;
        SessionIndexStatusText.Text = status switch
        {
            null => "",
            { Succeeded: false } => $"마지막 쓰기 실패({status.At.LocalDateTime:HH:mm:ss}): {status.Error} · 기록은 계속되며 다음 변경 때 다시 씁니다.",
            { Enabled: true } => $"마지막 쓰기: {status.At.LocalDateTime:yyyy-MM-dd HH:mm:ss}",
            _ => "꺼짐 · 파일 없음"
        };
        SessionIndexSummaryText.Text = SessionIndexNotice.Summary(settings.SessionIndexEnabled,
            settings.SessionIndexIncludeProjectNames, _store.SessionIndexPath);
    }

    private void ShowCleanupCandidatesClicked(object sender, RoutedEventArgs e)
    {
        Pages.SelectedIndex = 3;
        CleanupCandidateList.Focus();
    }

    private void SaveCleanupCandidateDaysClicked(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(CleanupCandidateDaysText.Text, out var days) || days is < 1 or > 3650)
        {
            MessageBox.Show(this, "기준일은 1~3650일로 입력해 주세요.");
            return;
        }
        _store.Settings = _store.Settings with { CleanupCandidateDays = days };
        RefreshAll();
        SetStatus($"미분류 세션 정리 기준을 {days}일로 저장했습니다.");
    }

    private void DeleteCleanupCandidatesClicked(object sender, RoutedEventArgs e)
    {
        if (_capturing)
        {
            MessageBox.Show(this, "현재 장면 저장이 끝난 뒤 다시 시도해 주세요.");
            return;
        }
        var selected = CleanupCandidateList.SelectedItems.Cast<CleanupCandidateRow>().ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show(this, "삭제할 세션을 선택해 주세요.");
            return;
        }
        var eligible = _store.ListCleanupCandidates(_store.Settings.CleanupCandidateDays)
            .Select(s => s.Id).ToHashSet();
        if (selected.Any(s => s.Id == _sessionId || !eligible.Contains(s.Id)))
        {
            RefreshAll();
            MessageBox.Show(this, "관계 또는 기준이 바뀐 세션이 있습니다. 목록을 다시 확인해 주세요.");
            return;
        }
        var scenes = selected.Sum(s => s.CaptureCount);
        var events = selected.Sum(s => s.EventCount);
        var message = $"선택한 세션 {selected.Count}개와 장면 {scenes}장, 개발 사건 {events}건을 삭제할까요?\n\n" +
            "프로젝트·콘텐츠 연결도 제거됩니다. 다른 세션에서 쓰는 동일 원본은 유지되며, 사용 기록의 제목과 링크는 남습니다.";
        if (MessageBox.Show(this, message, "미분류 세션 일괄 삭제", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        try
        {
            // Recheck after the confirmation dialog in case relations changed while it was open.
            eligible = _store.ListCleanupCandidates(_store.Settings.CleanupCandidateDays).Select(s => s.Id).ToHashSet();
            if (selected.Any(s => s.Id == _sessionId || !eligible.Contains(s.Id)))
            {
                RefreshAll();
                MessageBox.Show(this, "관계 또는 기준이 바뀐 세션이 있습니다. 삭제하지 않았습니다.");
                return;
            }
            var removed = 0;
            foreach (var candidate in selected) removed += _store.DeleteSession(candidate.Id);
            _selectedSessionId = null;
            RefreshAll();
            SetStatus($"세션 {selected.Count}개와 장면 {removed}장을 삭제했습니다.");
        }
        catch (Exception ex) when (ex is IOException or SqliteException)
        {
            RefreshAll();
            MessageBox.Show(this, "세션 삭제에 실패했습니다: " + ex.Message);
        }
    }
}
