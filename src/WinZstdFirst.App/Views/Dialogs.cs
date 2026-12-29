using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WinZstdFirst.Core;

namespace WinZstdFirst.App.Views;

/// <summary>코드로 만드는 간단한 모달 대화상자들. 모두 UI 스레드에서 호출해야 한다.</summary>
internal static class Dialogs
{
    /// <summary>버튼 중 하나를 고르게 한다. 창을 닫으면 null. 첫 번째 버튼이 기본(강조) 버튼.</summary>
    public static Task<int?> ChooseAsync(Window owner, string title, string message, params string[] buttons)
    {
        var dialog = CreateWindow(title);
        var panel = new StackPanel { Spacing = 16, Margin = new Thickness(20) };
        panel.Children.Add(new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(ButtonRow(buttons, i => dialog.Close((int?)i)));
        dialog.Content = panel;
        return dialog.ShowDialog<int?>(owner);
    }

    public static Task ShowMessageAsync(Window owner, string title, string message) =>
        ChooseAsync(owner, title, message, L.T("확인"));

    /// <summary>압축 해제 중 파일 충돌. 창을 닫으면 작업 취소.</summary>
    public static async Task<ConflictResolution> ShowConflictAsync(Window owner, FileConflict conflict)
    {
        var dialog = CreateWindow(L.T("파일이 이미 있습니다"));
        var applyAll = new CheckBox { Content = L.T("남은 충돌에도 모두 같은 동작 적용") };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = 12,
            RowSpacing = 4,
        };
        AddRow(grid, 0, L.T("기존 파일"), $"{Format.Bytes(conflict.ExistingSize)} · {Format.Date(conflict.ExistingModifiedUtc)}");
        // 일반 .zst는 풀기 전에 크기를 알 수 없다(-1).
        string incomingSize = conflict.IncomingSize < 0 ? L.T("크기는 풀어 봐야 앎") : Format.Bytes(conflict.IncomingSize);
        AddRow(grid, 1, L.T("압축 파일 안"), $"{incomingSize} · {Format.Date(conflict.IncomingModified)}");

        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = L.T("같은 이름의 파일이 이미 있습니다."), FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new SelectableTextBlock { Text = conflict.TargetPath, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(grid);
        panel.Children.Add(applyAll);

        ConflictAction[] actions = [ConflictAction.Overwrite, ConflictAction.Rename, ConflictAction.Skip, ConflictAction.Cancel];
        panel.Children.Add(ButtonRow([L.T("덮어쓰기"), L.T("이름 바꾸기"), L.T("건너뛰기"), L.T("작업 취소")], i => dialog.Close((int?)i)));
        dialog.Content = panel;

        int? choice = await dialog.ShowDialog<int?>(owner);
        var action = choice is { } c ? actions[c] : ConflictAction.Cancel;
        return new ConflictResolution(action, applyAll.IsChecked == true && action != ConflictAction.Cancel);
    }

    private static void AddRow(Grid grid, int row, string label, string value)
    {
        var l = new TextBlock { Text = label, Opacity = 0.7 };
        var v = new TextBlock { Text = value };
        Grid.SetRow(l, row);
        Grid.SetRow(v, row);
        Grid.SetColumn(v, 1);
        grid.Children.Add(l);
        grid.Children.Add(v);
    }

    private static Window CreateWindow(string title) => new()
    {
        Title = title,
        SizeToContent = SizeToContent.WidthAndHeight,
        MinWidth = 380,
        MaxWidth = 640,
        CanResize = false,
        ShowInTaskbar = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
    };

    private static StackPanel ButtonRow(string[] labels, Action<int> onClick)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };
        for (int i = 0; i < labels.Length; i++)
        {
            int index = i;
            var button = new Button { Content = labels[i], MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
            if (i == 0) button.Classes.Add("accent");
            button.Click += (_, _) => onClick(index);
            row.Children.Add(button);
        }
        return row;
    }
}
