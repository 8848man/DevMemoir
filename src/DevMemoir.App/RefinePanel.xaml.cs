using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using DevMemoir.App.Data;

namespace DevMemoir.App;

public partial class MainWindow
{
    private string? _refineInputKind;
    private string? _refineInputRef;
    private IReadOnlyList<long> _refineCaptureIds = [];
    private IReadOnlyList<long> _refineRecordedIds = [];
    private string? _refineRerunOf;
    private bool _refineLoading;
    private RefinePreview? _refinePreview;

    private static string FormatRefineHistory(RefineHistory history, int currentCount)
    {
        var steps = JsonSerializer.Deserialize<RefineStep[]>(history.Steps) ?? [];
        var labels = steps.Select(step => step.Command switch
        {
            "representative" => "반복 대표 " + (step.Mode ?? "representative"),
            "idle" => "기다린 화면" + (step.KeepLastIdle ? " · 마지막 남김" : ""),
            "app-change" => "앱 전환 " + (step.Mode ?? "first"),
            "reduce" => $"N장 {step.Count} · {step.Mode ?? "count"}",
            "split-screen" => $"작업 화면 · {step.Mode ?? "window"} · 최소 {step.MinCount} · 최대 {step.MaxGroups}",
            "event-flow" => "사건 흐름" + (step.IncludeSuggested ? " · 제안 포함" : ""),
            _ => step.Command
        });
        return $"정제 결과 · {string.Join(" → ", labels)} · {DateTimeOffset.Parse(history.CreatedAt).LocalDateTime:g} · " +
            $"{history.InputKind} {history.InputCaptureIds.Count}장 → 현재 {currentCount}장" +
            (history.Edited ? " · 실행 뒤 편집됨" : "") +
            (history.MissingCount > 0 ? $" · 삭제된 장면 {history.MissingCount}개" : "");
    }

    private void RefineSessionClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedSessionId is not string session) return;
        OpenRefine("session", session, _store.RefineInputIds("session", session),
            SessionHeading.Text + " · 정제", null, null);
    }

    private void RefineSelectionClicked(object sender, RoutedEventArgs e)
    {
        var ids = TimelineList.SelectedItems.OfType<CaptureRow>().Select(x => x.Id).ToList();
        if (ids.Count == 0) { MessageBox.Show(this, "장면을 하나 이상 선택해 주세요."); return; }
        OpenRefine("selection", JsonSerializer.Serialize(ids), ids, "선택한 장면 · 정제", null, null);
    }

    private void RefineContentClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedContentId is not long content) return;
        OpenRefine("content", content.ToString(), _store.RefineInputIds("content", content.ToString()),
            ContentDetailHeading.Text + " · 정제", _selectedProjectId, null);
    }

    private void RefineRerunClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedContentId is not long content) return;
        var history = _store.RefineHistoryForContent(content);
        if (history is null) return;
        var steps = JsonSerializer.Deserialize<RefineStep[]>(history.Steps) ?? [];
        var ids = history.InputCaptureIds;
        OpenRefine(history.InputKind, history.InputRef, ids,
            ContentDetailHeading.Text + " · 다시 실행", _selectedProjectId, history.RunId);
        _refineLoading = true;
        RefineOmitCombo.SelectedIndex = steps.FirstOrDefault(x => x.Command is "representative" or "idle" or "app-change")?.Command switch
        { "representative" => 1, "idle" => 2, "app-change" => 3, _ => 0 };
        RefineGroupCombo.SelectedIndex = steps.FirstOrDefault(x => x.Command is "reduce" or "split-screen" or "event-flow")?.Command switch
        { "reduce" => 1, "split-screen" => 2, "event-flow" => 3, _ => 0 };
        ConfigureRefineModes();
        var omit = steps.FirstOrDefault(x => x.Command is "representative" or "idle" or "app-change");
        var group = steps.FirstOrDefault(x => x.Command is "reduce" or "split-screen" or "event-flow");
        SelectMode(RefineOmitModeCombo, omit?.Mode);
        SelectMode(RefineGroupModeCombo, group?.Mode);
        RefineKeepIdleCheck.IsChecked = omit?.KeepLastIdle == true;
        RefineCountText.Text = (group?.Command == "split-screen" ? group.MinCount : group?.Count ?? 10).ToString();
        RefineMaxText.Text = (group?.MaxGroups ?? 12).ToString();
        RefineSuggestedCheck.IsChecked = group?.IncludeSuggested == true;
        RefineRolesText.Text = group?.RoleOrder ?? "context,repro,error,before,attempt,after,verification";
        _refineLoading = false;
        UpdateRefinePreview();
    }

    private void OpenRefine(string kind, string reference, IReadOnlyList<long> ids, string title,
        long? projectId, string? rerunOf)
    {
        _refineLoading = true;
        _refineInputKind = kind;
        _refineInputRef = reference;
        _refineCaptureIds = ids;
        _refineRecordedIds = ids;
        _refineRerunOf = rerunOf;
        RefineCurrentInputCheck.IsChecked = false;
        RefineCurrentInputCheck.Visibility = rerunOf is not null && (kind is "session" or "content")
            ? Visibility.Visible : Visibility.Collapsed;
        RefineInputText.Text = $"{kind} · 입력 {ids.Count}장";
        RefineProjectCombo.ItemsSource = _store.ListProjects();
        RefineProjectCombo.SelectedValue = projectId ?? (_store.ListProjects().Count == 1 ? _store.ListProjects()[0].Id : null);
        RefineTitleText.Text = title;
        RefineOmitCombo.SelectedIndex = 0;
        RefineGroupCombo.SelectedIndex = kind == "dev_event" ? 3 : 0;
        RefineSuggestedCheck.IsChecked = false;
        RefineRolesText.Text = "context,repro,error,before,attempt,after,verification";
        ConfigureRefineModes();
        RefineSidebar.Visibility = Visibility.Visible;
        RefineScrim.Visibility = Visibility.Visible;
        _refineLoading = false;
        UpdateRefinePreview();
    }

    private void RefineCurrentInputChanged(object sender, RoutedEventArgs e)
    {
        if (_refineLoading || _refineInputKind is null || _refineInputRef is null) return;
        try
        {
            _refineCaptureIds = RefineCurrentInputCheck.IsChecked == true
                ? _store.RefineInputIds(_refineInputKind, _refineInputRef) : _refineRecordedIds;
            RefineInputText.Text = $"{_refineInputKind} · 입력 {_refineCaptureIds.Count}장";
            UpdateRefinePreview();
        }
        catch (ArgumentException) { RefineCurrentInputCheck.IsChecked = false; }
    }

    private static string? SelectedTag(ComboBox combo) => (combo.SelectedItem as ComboBoxItem)?.Tag as string;

    private static void SelectMode(ComboBox combo, string? mode)
    {
        foreach (var item in combo.Items.OfType<ComboBoxItem>())
            if (Equals(item.Tag, mode)) { combo.SelectedItem = item; return; }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private void ConfigureRefineModes()
    {
        var omit = SelectedTag(RefineOmitCombo);
        var group = SelectedTag(RefineGroupCombo);
        var oldOmit = SelectedTag(RefineOmitModeCombo);
        var oldGroup = SelectedTag(RefineGroupModeCombo);
        RefineOmitModeCombo.Items.Clear();
        var omitModes = omit switch
        {
            "representative" => new[] { ("묶음 대표", "representative"), ("첫 장", "first"), ("마지막 장", "last") },
            "app-change" => new[] { ("첫 장", "first"), ("마지막 장", "last"), ("첫·마지막 장", "both") },
            _ => []
        };
        foreach (var (label, tag) in omitModes) RefineOmitModeCombo.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
        SelectMode(RefineOmitModeCombo, oldOmit);
        RefineOmitModeCombo.Visibility = omitModes.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RefineKeepIdleCheck.Visibility = omit == "idle" ? Visibility.Visible : Visibility.Collapsed;
        RefineGroupModeCombo.Items.Clear();
        var groupModes = group switch
        {
            "reduce" => new[] { ("장수 균등", "count"), ("시간 균등", "time") },
            "split-screen" => new[] { ("앱+창 제목", "window"), ("앱만", "app") },
            _ => []
        };
        foreach (var (label, tag) in groupModes) RefineGroupModeCombo.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
        SelectMode(RefineGroupModeCombo, oldGroup);
        RefineGroupModeCombo.Visibility = groupModes.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RefineSuggestedCheck.Visibility = RefineRolesLabel.Visibility = RefineRolesText.Visibility = group == "event-flow" ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in RefineGroupCombo.Items.OfType<ComboBoxItem>())
            if (Equals(item.Tag, "event-flow")) item.IsEnabled = _refineInputKind == "dev_event";
        RefineCountLabel.Visibility = RefineCountText.Visibility = group is "reduce" or "split-screen" ? Visibility.Visible : Visibility.Collapsed;
        RefineMaxLabel.Visibility = RefineMaxText.Visibility = group == "split-screen" ? Visibility.Visible : Visibility.Collapsed;
        RefineCountLabel.Text = group == "split-screen" ? "최소 장수" : "N";
    }

    private void RefineChanged(object sender, RoutedEventArgs e)
    {
        if (_refineLoading || RefineSidebar is null || RefineSidebar.Visibility != Visibility.Visible) return;
        if (ReferenceEquals(sender, RefineOmitCombo) || ReferenceEquals(sender, RefineGroupCombo))
        {
            _refineLoading = true;
            ConfigureRefineModes();
            _refineLoading = false;
        }
        UpdateRefinePreview();
    }

    private RefineRequest BuildRefineRequest()
    {
        var omit = SelectedTag(RefineOmitCombo);
        var group = SelectedTag(RefineGroupCombo);
        if (RefineProjectCombo.SelectedValue is not long project) throw new ArgumentException("프로젝트를 선택해 주세요.");
        if (group is "reduce" or "split-screen" && !int.TryParse(RefineCountText.Text, out _))
            throw new ArgumentException("장수를 숫자로 입력해 주세요.");
        if (group == "split-screen" && !int.TryParse(RefineMaxText.Text, out _))
            throw new ArgumentException("최대 묶음 수를 숫자로 입력해 주세요.");
        return new RefineRequest(_refineInputKind!, _refineInputRef!, _refineCaptureIds, project,
            RefineTitleText.Text,
            string.IsNullOrEmpty(omit) ? null : new RefineStep(omit, Mode: SelectedTag(RefineOmitModeCombo),
                KeepLastIdle: RefineKeepIdleCheck.IsChecked == true),
            string.IsNullOrEmpty(group) ? null : new RefineStep(group, Mode: SelectedTag(RefineGroupModeCombo),
                Count: group == "reduce" ? int.Parse(RefineCountText.Text) : 10,
                MinCount: group == "split-screen" ? int.Parse(RefineCountText.Text) : 2,
                MaxGroups: group == "split-screen" ? int.Parse(RefineMaxText.Text) : 12,
                IncludeSuggested: group == "event-flow" && RefineSuggestedCheck.IsChecked == true,
                RoleOrder: group == "event-flow" ? RefineRolesText.Text : null), _refineRerunOf);
    }

    private void UpdateRefinePreview()
    {
        try
        {
            _refinePreview = _store.PreviewRefine(BuildRefineRequest());
            RefinePreviewText.Text = $"{_refinePreview.Scenes.Count}장 중 {_refinePreview.RemovedCount}장 생략 · 결과 {_refinePreview.KeptCount}장 · 콘텐츠 {_refinePreview.Parts.Count}개";
            RefineNoticeText.Text = string.Join(" · ", _refinePreview.Notices);
            RefinePreviewList.ItemsSource = _refinePreview.Scenes;
            ConfirmRefineButton.IsEnabled = _refinePreview.KeptCount > 0;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            _refinePreview = null;
            RefinePreviewText.Text = ex.Message;
            RefineNoticeText.Text = "";
            RefinePreviewList.ItemsSource = null;
            ConfirmRefineButton.IsEnabled = false;
        }
    }

    private void ConfirmRefineClicked(object sender, RoutedEventArgs e)
    {
        if (_refinePreview is null || _refinePreview.KeptCount == 0) return;
        try
        {
            var result = _store.ConfirmRefine(BuildRefineRequest());
            CloseRefineClicked(sender, e);
            Pages.SelectedIndex = 1;
            _selectedProjectId = (long)RefineProjectCombo.SelectedValue;
            _selectedContentId = result.ContentIds[0];
            _contentDetailOpen = true;
            ProjectLandingPanel.Visibility = Visibility.Collapsed;
            ContentWorkspacePanel.Visibility = Visibility.Visible;
            ApplyContentView();
            RefreshAll();
            SetStatus($"정제 결과 콘텐츠 {result.ContentIds.Count}개를 만들었습니다.");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        { MessageBox.Show(this, ex.Message); UpdateRefinePreview(); }
    }

    private void CloseRefineClicked(object sender, RoutedEventArgs e)
    {
        RefineSidebar.Visibility = Visibility.Collapsed;
        RefineScrim.Visibility = Visibility.Collapsed;
        _refinePreview = null;
    }
}
