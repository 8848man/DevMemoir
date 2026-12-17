using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DevMemoir.App.Data;

namespace DevMemoir.App;

internal static class RelationshipDialogs
{
    private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(25, 32, 54));
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(104, 114, 137));

    public static (string Title, IReadOnlyList<long> Projects, string NewProject)? ChooseProjects(
        Window owner, SessionRow session, IReadOnlyList<ProjectRow> projects)
    {
        var dialog = CreateWindow(owner, "세션을 프로젝트에 연결", 470, 560);
        var body = new StackPanel { Margin = new Thickness(24) };
        body.Children.Add(Heading("연관된 프로젝트가 있으신가요?"));
        body.Children.Add(Note($"{session.TimeRange} · {session.CaptureCount}장\n선택한 프로젝트에 이 세션의 장면을 한꺼번에 보관합니다."));
        body.Children.Add(Label("세션 제목"));
        var title = Input(session.DisplayTitle);
        body.Children.Add(title);
        body.Children.Add(Label("프로젝트 선택 · 여러 개 가능"));
        var choices = new List<(long Id, CheckBox Box)>();
        var projectStack = new StackPanel();
        foreach (var project in projects)
        {
            var box = new CheckBox { Content = project.Name, Margin = new Thickness(0, 7, 0, 7), FontSize = 13 };
            projectStack.Children.Add(box);
            choices.Add((project.Id, box));
        }
        if (projects.Count == 0) projectStack.Children.Add(Note("아직 프로젝트가 없습니다. 아래에서 새 프로젝트를 만들 수 있습니다."));
        body.Children.Add(new Border
        {
            Child = new ScrollViewer { Content = projectStack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            Height = 175, Padding = new Thickness(12), Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(228, 232, 240)), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10)
        });
        body.Children.Add(Label("새 프로젝트 이름 · 선택"));
        var newProject = Input("");
        body.Children.Add(newProject);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var later = ActionButton("나중에", false);
        later.Click += (_, _) => dialog.DialogResult = false;
        var save = ActionButton("프로젝트에 연결", true);
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(title.Text)) { MessageBox.Show(dialog, "세션 제목을 입력해 주세요."); return; }
            if (!choices.Any(c => c.Box.IsChecked == true) && string.IsNullOrWhiteSpace(newProject.Text))
            { MessageBox.Show(dialog, "프로젝트를 선택하거나 새 이름을 입력해 주세요."); return; }
            dialog.DialogResult = true;
        };
        actions.Children.Add(later);
        actions.Children.Add(save);
        body.Children.Add(actions);
        dialog.Content = body;
        if (dialog.ShowDialog() != true) return null;
        return (title.Text.Trim(), choices.Where(c => c.Box.IsChecked == true).Select(c => c.Id).ToList(), newProject.Text.Trim());
    }

    public static IReadOnlyList<long>? ChooseContents(Window owner, ProjectCaptureRow capture,
        IReadOnlyList<ContentRelationRow> contents)
    {
        var dialog = CreateWindow(owner, "장면을 콘텐츠에 연결", 450, 480);
        var body = new StackPanel { Margin = new Thickness(24) };
        body.Children.Add(Heading("어느 콘텐츠에 넣을까요?"));
        body.Children.Add(Note($"{capture.WindowTitle}\n{capture.SessionTitle} · {capture.SessionTime}"));
        var choices = new List<(ContentRelationRow Row, CheckBox Box)>();
        var list = new StackPanel();
        foreach (var content in contents)
        {
            var box = new CheckBox
            {
                Content = content.Title + (content.Published ? " · 사용처 있음" : ""),
                IsChecked = content.ContainsCapture, IsEnabled = content.CanEdit,
                Margin = new Thickness(0, 9, 0, 9), FontSize = 13
            };
            list.Children.Add(box);
            choices.Add((content, box));
        }
        if (contents.Count == 0) list.Children.Add(Note("이 프로젝트에 콘텐츠가 없습니다. 콘텐츠를 먼저 만들어 주세요."));
        body.Children.Add(new Border
        {
            Child = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            Height = 235, Padding = new Thickness(14), Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(228, 232, 240)), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10)
        });
        body.Children.Add(Note("체크한 콘텐츠에 장면을 추가합니다. 여러 콘텐츠에 연결할 수 있습니다."));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var cancel = ActionButton("취소", false);
        cancel.Click += (_, _) => dialog.DialogResult = false;
        var save = ActionButton("연결 저장", true);
        save.IsEnabled = contents.Any(c => c.CanEdit);
        save.Click += (_, _) => dialog.DialogResult = true;
        actions.Children.Add(cancel);
        actions.Children.Add(save);
        body.Children.Add(actions);
        dialog.Content = body;
        if (dialog.ShowDialog() != true) return null;
        return choices.Where(c => c.Box.IsChecked == true).Select(c => c.Row.Id).ToList();
    }

    private static Window CreateWindow(Window owner, string title, double width, double height) => new()
    {
        Owner = owner, Title = title, Width = width, Height = height, MinWidth = width, MinHeight = height,
        WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
        Background = new SolidColorBrush(Color.FromRgb(245, 247, 251)), Foreground = Ink,
        FontFamily = new FontFamily("Segoe UI")
    };

    private static TextBlock Heading(string value) => new()
    { Text = value, FontSize = 21, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 10) };

    private static TextBlock Note(string value) => new()
    { Text = value, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) };

    private static TextBlock Label(string value) => new()
    { Text = value, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 7) };

    private static TextBox Input(string value) => new()
    { Text = value, MinHeight = 37, Padding = new Thickness(9), BorderBrush = new SolidColorBrush(Color.FromRgb(220, 225, 236)), BorderThickness = new Thickness(1) };

    private static Button ActionButton(string value, bool primary) => new()
    {
        Content = value, MinHeight = 38, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(7, 0, 0, 0),
        Background = primary ? new SolidColorBrush(Color.FromRgb(98, 89, 232)) : Brushes.White,
        Foreground = primary ? Brushes.White : Ink,
        BorderBrush = new SolidColorBrush(Color.FromRgb(228, 232, 240)), BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand
    };
}
