using System.Windows;
using System.Windows.Controls;

namespace DevMemoir.App;

internal static class PrivacyNotice
{
    // Add future notices here. Only a version that expands collection requires renewed consent.
    internal const int Version = 1;
    internal static readonly int[] ExpandedCollectionVersions = [1];

    internal static bool NeedsConsent(int acceptedVersion) =>
        ExpandedCollectionVersions.Any(version => version > acceptedVersion && version <= Version);

    internal static string Text(string dataRoot) => $"""
        개인정보 고지 · 버전 {Version}

        수집하는 것: 활성 창 이미지, 촬영 시각, 캡처 트리거, 앱 실행 파일 이름, 창 제목.
        수집하지 않는 것: 키 입력 내용, 클립보드, 파일 전문, 브라우저 URL, 네트워크 응답.

        저장 위치: {dataRoot}
        자료는 이 기기의 로컬 저장소에 보관하며 원격으로 전송하지 않습니다. AI API 전송은 꺼져 있습니다.

        미발행 원본과 콘텐츠 밖의 프로젝트 보관 장면은 사용자가 삭제할 때까지 보관합니다. 발행 자료는 발행 후 1개월이 지난 뒤, 자료 사용량이 삭제 시작 용량을 초과할 때만 자동 정리 후보가 됩니다. 공유 중인 원본은 다른 미발행·미만료 콘텐츠 참조를 보호합니다. 현재 용량 기준은 설정에서 확인하거나 변경할 수 있습니다.

        기록은 언제든 일시정지하거나 종료할 수 있습니다. 설정에서 앱 실행 파일 이름 또는 창 제목으로 제외하고, 장면·세션을 선택해 삭제할 수 있습니다. 기록을 다시 켜면 사용자가 끄기 전까지 선택이 유지되며 앱 재시작 뒤에도 재개될 수 있습니다.
        """;

    internal static bool ShowConsent(Window owner, string dataRoot)
    {
        var accepted = false;
        var dialog = new Window
        {
            Title = "DevMemoir 개인정보 고지",
            Owner = owner,
            Width = 600,
            Height = 520,
            MinWidth = 460,
            MinHeight = 380,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new DockPanel { Margin = new Thickness(22) }
        };
        var layout = (DockPanel)dialog.Content;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "취소", MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        var agree = new Button { Content = "고지 확인 후 기록 시작", MinWidth = 170, IsDefault = true };
        cancel.Click += (_, _) => dialog.Close();
        agree.Click += (_, _) => { accepted = true; dialog.Close(); };
        buttons.Children.Add(cancel);
        buttons.Children.Add(agree);
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);
        layout.Children.Add(new ScrollViewer
        {
            Margin = new Thickness(0, 0, 0, 18),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = Text(dataRoot), TextWrapping = TextWrapping.Wrap, FontSize = 14 }
        });
        dialog.ShowDialog();
        return accepted;
    }
}
