using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using WinZstdFirst.Core;

namespace WinZstdFirst.App.Views;

/// <summary>인자 없이 실행했을 때의 시작 창.</summary>
public partial class MainWindow : Window
{
    public MainWindow() : this(null) { }

    internal MainWindow(string? message)
    {
        InitializeComponent();
        ShowMessage(message);
        UpdateShellStatus();

        DragDrop.SetAllowDrop(DropZone, true);
        DropZone.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        });
        DropZone.AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private void ShowMessage(string? message)
    {
        MessageText.Text = message;
        MessageText.IsVisible = !string.IsNullOrEmpty(message);
    }

    private void UpdateShellStatus()
    {
        if (!OperatingSystem.IsWindows())
        {
            ShellStatusText.Text = "Windows에서만 지원합니다.";
            RegisterButton.IsEnabled = UnregisterButton.IsEnabled = false;
            return;
        }
        bool registered = ShellIntegration.IsRegistered();
        ShellStatusText.Text = registered
            ? $"등록됨 · {Environment.ProcessPath}\nWindows 11에서는 우클릭 → \"더 많은 옵션 표시\" 안에 있습니다."
            : "등록되어 있지 않습니다. 등록하면 파일/폴더 우클릭으로 바로 압축하고 풀 수 있습니다.";
        UnregisterButton.IsEnabled = registered;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? [];
        if (paths.Count == 0) return;

        if (paths.Count == 1 && File.Exists(paths[0]) && ArchiveNaming.IsArchivePath(paths[0]))
            new ExtractWindow(paths[0]).Show();
        else
            new CompressWindow(paths).Show();
    }

    private async void OnCompressFiles(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "압축할 파일 선택", AllowMultiple = true });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0) new CompressWindow(paths).Show();
    }

    private async void OnCompressFolder(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "압축할 폴더 선택", AllowMultiple = true });
        var paths = folders.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0) new CompressWindow(paths).Show();
    }

    private async void OnExtract(object? sender, RoutedEventArgs e)
    {
        if (await PickArchiveAsync() is { } path) new ExtractWindow(path).Show();
    }

    private async void OnOpen(object? sender, RoutedEventArgs e)
    {
        if (await PickArchiveAsync() is { } path) new ExplorerWindow(path).Show();
    }

    private async Task<string?> PickArchiveAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "압축 파일 선택",
            FileTypeFilter = [ExtractWindow.ArchiveFileType, FilePickerFileTypes.All],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private void OnRegister(object? sender, RoutedEventArgs e)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            ShellIntegration.Register();
            ShowMessage("탐색기 우클릭 메뉴를 등록했습니다.");
        }
        catch (Exception ex)
        {
            ShowMessage("등록 실패: " + ex.Message);
        }
        UpdateShellStatus();
    }

    private void OnUnregister(object? sender, RoutedEventArgs e)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            ShellIntegration.Unregister();
            ShowMessage("탐색기 우클릭 메뉴를 해제했습니다.");
        }
        catch (Exception ex)
        {
            ShowMessage("해제 실패: " + ex.Message);
        }
        UpdateShellStatus();
    }
}
