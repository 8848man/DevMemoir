using System.Windows;
using System.Windows.Controls;
using DevMemoir.App.Data;

namespace DevMemoir.App;

internal sealed class DevEventsWindow : Window
{
    private readonly AppStore _store;
    private readonly string _sessionId;
    private readonly ListBox _events = new() { Height = 130 };
    private readonly ListBox _entries = new() { Height = 120 };
    private readonly ListBox _evidence = new() { Height = 120 };
    private readonly ListBox _gaps = new() { Height = 80 };
    private readonly TextBox _title = new() { Width = 300 };
    private readonly TextBox _body = new() { Width = 520, Height = 55, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true };
    private readonly ComboBox _kind = Choices("problem", "performance", "change", "other");
    private readonly ComboBox _entryType = Choices("observation", "hypothesis", "attempt", "action", "verification", "note");
    private readonly ComboBox _outcome = Choices("pass", "fail", "inconclusive");
    private readonly ComboBox _capture = new() { Width = 360 };
    private readonly ComboBox _role = Choices("context", "before", "after", "error", "repro", "attempt", "verification");
    private readonly ComboBox _verification = new() { Width = 300 };
    public string? RefineEventId { get; private set; }
    public string? RefineEventTitle { get; private set; }

    public DevEventsWindow(Window owner, AppStore store, string sessionId)
    {
        Owner = owner;
        _store = store;
        _sessionId = sessionId;
        Title = "개발 사건 · 사용자 기록과 증거 링크";
        Width = 870;
        Height = 800;
        MinWidth = 690;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(18) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(Label("사건 열기 · 선택한 세션에 기록합니다"));
        panel.Children.Add(Row(_title, _kind, Button("사건 열기", () =>
        {
            var id = _store.OpenUserDevEvent(_sessionId, _title.Text, (string)_kind.SelectedItem);
            _title.Clear(); Refresh(id);
        })));
        panel.Children.Add(Label("사건 목록"));
        _events.SelectionChanged += (_, _) => RefreshDetails();
        panel.Children.Add(_events);
        panel.Children.Add(Button("사건 흐름으로 묶기", () =>
        {
            var selected = _events.SelectedItem as AppStore.DevEventRow ?? throw new InvalidOperationException("사건을 선택하세요.");
            RefineEventId = selected.Id;
            RefineEventTitle = selected.Title;
            DialogResult = true;
        }));
        panel.Children.Add(Row(Button("재개", () => SetState("open")), Button("재검증됨", () => SetState("resolved_verified")),
            Button("재검증 없음", () => SetState("resolved_unverified")), Button("중단", () => SetState("abandoned"))));
        panel.Children.Add(Label("관찰·검증 메모 (검증 항목은 결과를 선택하세요)"));
        panel.Children.Add(Row(_entryType, _outcome));
        panel.Children.Add(Row(_body, Button("항목 추가", () =>
        {
            var id = SelectedId();
            _store.AddUserDevEntry(id, (string)_entryType.SelectedItem, _body.Text,
                (string)_entryType.SelectedItem == "verification" ? (string)_outcome.SelectedItem : null);
            _body.Clear(); RefreshDetails();
        })));
        panel.Children.Add(Label("항목 · 기록은 덧붙이기 전용"));
        panel.Children.Add(_entries);
        panel.Children.Add(Label("장면을 직접 연결 · 재검증 근거라면 통과한 검증 항목을 선택하세요"));
        panel.Children.Add(Row(_capture, _role));
        panel.Children.Add(Row(_verification, Button("장면 링크 확정", () =>
        {
            if (_capture.SelectedItem is not CaptureChoice scene) throw new InvalidOperationException("장면을 선택하세요.");
            var role = (string)_role.SelectedItem;
            var entry = role == "verification" ? (_verification.SelectedItem as AppStore.DevEntryRow)?.Id : null;
            if (role == "verification" && entry is null) throw new InvalidOperationException("통과한 검증 항목을 선택하세요.");
            _store.AddUserDevCaptureLink(SelectedId(), scene.Id, role, entry);
            RefreshDetails();
        })));
        panel.Children.Add(Label("증거 링크 · suggested는 확정 전 제안입니다"));
        panel.Children.Add(_evidence);
        panel.Children.Add(Row(Button("제안 확정", () => ChangeEvidence(true)), Button("링크 지우기", () => ChangeEvidence(false))));
        panel.Children.Add(Label("사건 기간의 기록 공백 · 제외 창, 일시정지, 삭제 증거는 여기와 항목에 표시됩니다"));
        panel.Children.Add(_gaps);
        Refresh();
    }

    private static ComboBox Choices(params string[] values) => new() { Width = 155, ItemsSource = values, SelectedIndex = 0 };
    private static TextBlock Label(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 5) };
    private static StackPanel Row(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
        foreach (var child in children)
        {
            child.SetValue(MarginProperty, new Thickness(0, 0, 8, 0));
            row.Children.Add(child);
        }
        return row;
    }
    private Button Button(string text, Action action)
    {
        var button = new Button { Content = text, Padding = new Thickness(9, 5, 9, 5) };
        button.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            { MessageBox.Show(this, ex.Message, "개발 사건", MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        return button;
    }
    private string SelectedId() => (_events.SelectedItem as AppStore.DevEventRow)?.Id ??
        throw new InvalidOperationException("사건을 선택하세요.");
    private void SetState(string state) { _store.SetDevEventState(SelectedId(), state); Refresh(SelectedId()); }
    private void ChangeEvidence(bool confirm)
    {
        if (_evidence.SelectedItem is not AppStore.DevEvidenceRow selected) throw new InvalidOperationException("증거 링크를 선택하세요.");
        _store.SetDevEvidenceState(SelectedId(), selected, confirm);
        RefreshDetails();
    }
    private void Refresh(string? select = null)
    {
        select ??= (_events.SelectedItem as AppStore.DevEventRow)?.Id;
        var rows = _store.ListDevEvents(_sessionId);
        _events.ItemsSource = rows;
        _events.SelectedItem = rows.FirstOrDefault(e => e.Id == select) ?? rows.FirstOrDefault();
        _capture.ItemsSource = _store.ListCapturesForSession(_sessionId)
            .Select(c => new CaptureChoice(c.Id, c.CapturedAt, c.AppName)).ToList();
        RefreshDetails();
    }
    private void RefreshDetails()
    {
        if (_events.SelectedItem is not AppStore.DevEventRow selected)
        { _entries.ItemsSource = null; _evidence.ItemsSource = null; _gaps.ItemsSource = null; return; }
        var entries = _store.ListDevEntries(selected.Id);
        _entries.ItemsSource = entries;
        _verification.ItemsSource = entries.Where(e => e.Type == "verification" && e.Outcome == "pass").ToList();
        _evidence.ItemsSource = _store.ListDevEvidence(selected.Id);
        _gaps.ItemsSource = _store.ListDevGaps(selected.Id);
    }
    private sealed record CaptureChoice(long Id, string At, string App)
    {
        public override string ToString() => $"#{Id} · {DateTimeOffset.Parse(At).LocalDateTime:g} · {App}";
    }
}
