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
        ChooseAsync(owner, title, message, "확인");

    /// <summary>암호 입력. 취소하면 null.</summary>
    public static Task<string?> PromptPasswordAsync(Window owner, string title, string message)
    {
        var dialog = CreateWindow(title);
        var box = new TextBox { PasswordChar = '●', Watermark = "암호", MinWidth = 320 };
        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(box);
        panel.Children.Add(ButtonRow(["확인", "취소"], i => dialog.Close(i == 0 ? box.Text ?? "" : null)));
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) dialog.Close(box.Text ?? "");
        };
        dialog.Content = panel;
        dialog.Opened += (_, _) => box.Focus();
        return dialog.ShowDialog<string?>(owner);
    }

    /// <summary>압축 해제 중 파일 충돌. 창을 닫으면 작업 취소.</summary>
    public static async Task<ConflictResolution> ShowConflictAsync(Window owner, FileConflict conflict)
    {
        var dialog = CreateWindow("파일이 이미 있습니다");
        var applyAll = new CheckBox { Content = "남은 충돌에도 모두 같은 동작 적용" };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = 12,
            RowSpacing = 4,
        };
        AddRow(grid, 0, "기존 파일", $"{Format.Bytes(conflict.ExistingSize)} · {Format.Date(conflict.ExistingModifiedUtc)}");
        AddRow(grid, 1, "압축 파일 안", $"{Format.Bytes(conflict.IncomingSize)} · {Format.Date(conflict.IncomingModified)}");

        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "같은 이름의 파일이 이미 있습니다.", FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new SelectableTextBlock { Text = conflict.TargetPath, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(grid);
        panel.Children.Add(applyAll);

        ConflictAction[] actions = [ConflictAction.Overwrite, ConflictAction.Rename, ConflictAction.Skip, ConflictAction.Cancel];
        panel.Children.Add(ButtonRow(["덮어쓰기", "이름 바꾸기", "건너뛰기", "작업 취소"], i => dialog.Close((int?)i)));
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
