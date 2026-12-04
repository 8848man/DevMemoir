using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DevMemoir.App.Data;
using Microsoft.Data.Sqlite;

namespace DevMemoir.App;

// Exercises the real WPF buttons and modal notice against an isolated store.
// The test windows never start the capture timer or inspect other applications.
internal static class PrivacyUiSelfTest
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static MainWindow Open(string root)
    {
        var window = new MainWindow(root, skipCaptureForSelfTest: true)
        {
            Width = 1200, Height = 800, Left = -12000, Top = -12000, ShowActivated = false
        };
        window.Show();
        return window;
    }

    private static void ClickWithNotice(MainWindow owner, Button action, string root, bool accept)
    {
        owner.Dispatcher.BeginInvoke(new Action(() =>
        {
            var dialog = Application.Current.Windows.Cast<Window>()
                .Single(w => w.Title == "DevMemoir 개인정보 고지");
            Require(Descendants<TextBlock>(dialog).Any(t => t.Text == PrivacyNotice.Text(root)),
                "The modal notice must show the current privacy text.");
            var caption = accept ? "고지 확인 후 기록 시작" : "취소";
            var button = Descendants<Button>(dialog).Single(b => Equals(b.Content, caption));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }));
        action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    public static async Task RunAsync()
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var root = Path.Combine(Path.GetTempPath(), "DevMemoirPrivacyUiTest-" + Guid.NewGuid().ToString("N"));
        var resultPath = Path.Combine(Path.GetTempPath(), "devmemoir-privacy-ui-check.json");
        MainWindow? window = null;
        try
        {
            window = Open(root);
            var store = new AppStore(root);
            Require(store.ListSessions().Count == 0 && store.ListCaptures().Count == 0,
                "Fresh store must have no records.");
            ClickWithNotice(window, window.StartButton, root, accept: false);
            Require(store.ListSessions().Count == 0 && store.ListCaptures().Count == 0
                && !store.Settings.RecordingEnabled && !store.Settings.ConsentGranted,
                "Declining the notice must leave zero records and recording off.");

            ClickWithNotice(window, window.StartButton, root, accept: true);
            Require(store.Settings.RecordingEnabled && store.Settings.ConsentNoticeVersion == PrivacyNotice.Version
                && store.ListSessions().Count == 1 && store.ListCaptures().Count == 0,
                "Accepting the notice must save its version and start a capture-free test session.");
            Require(window.PrivacySummaryText.Text == PrivacyNotice.Text(root)
                && window.AcceptedNoticeVersionText.Text.Contains($"수락한 고지 버전: {PrivacyNotice.Version}"),
                "Settings summary and accepted version must match the modal notice.");
            window.Pages.SelectedIndex = window.Pages.Items.Count - 1;
            window.UpdateLayout();
            Require(window.Pages.SelectedItem is TabItem { Header: "설정" }
                && window.PrivacySummaryText.Text == PrivacyNotice.Text(root),
                "The settings page must contain the current privacy summary.");
            window.Close();

            window = Open(root);
            Require(store.Settings.RecordingEnabled && !store.Settings.Paused
                && store.Settings.ConsentNoticeVersion == PrivacyNotice.Version
                && store.ListSessions().Count == 2 && store.ListCaptures().Count == 0,
                "Accepted notice and recording preference must survive restart.");
            window.Close();

            // Version 0 represents an earlier accepted notice when version 1 expands collection.
            store.Settings = store.Settings with { ConsentGranted = true, ConsentNoticeVersion = 0 };
            Require(PrivacyNotice.NeedsConsent(store.Settings.ConsentNoticeVersion),
                "An expanded collection version must require renewed consent.");
            window = Open(root);
            Require(store.Settings.Paused && store.ListSessions().Count == 2
                && store.ListCaptures().Count == 0,
                "Restart with an older accepted version must pause before recording.");
            ClickWithNotice(window, window.PauseButton, root, accept: false);
            Require(store.Settings.Paused && store.Settings.ConsentNoticeVersion == 0
                && store.ListSessions().Count == 2 && store.ListCaptures().Count == 0,
                "Declining renewed consent must keep recording paused and add zero records.");
            ClickWithNotice(window, window.PauseButton, root, accept: true);
            Require(!store.Settings.Paused && store.Settings.ConsentNoticeVersion == PrivacyNotice.Version
                && store.ListSessions().Count == 3 && store.ListCaptures().Count == 0,
                "Renewed consent must save the expanded notice version before resuming.");
            File.WriteAllText(resultPath, JsonSerializer.Serialize(new
            {
                success = true, declinedCaptures = 0, acceptedVersion = PrivacyNotice.Version,
                restartRetainedConsent = true, expandedVersionRequiredRenewal = true,
                settingsSummaryMatchesNotice = true
            }));
        }
        catch (Exception ex)
        {
            File.WriteAllText(resultPath, JsonSerializer.Serialize(new { success = false, error = ex.ToString() }));
            Environment.ExitCode = 1;
        }
        finally
        {
            window?.Close();
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            await Task.Yield();
            Application.Current.Shutdown(Environment.ExitCode);
        }
    }
}
