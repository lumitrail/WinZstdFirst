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
            ShellStatusText.Text = L.T("Windows에서만 지원합니다.");
            RegisterButton.IsEnabled = UnregisterButton.IsEnabled = false;
            return;
        }
        string? registeredExe = ShellIntegration.GetRegisteredExePath();
        bool registered = registeredExe is not null;
        bool sameExe = registered && ShellIntegration.IsRegisteredToCurrentExe();
        // 예전 버전으로 등록했거나 DLL 등록에 실패했던 경우: exe는 같아도 드래그 앤 드롭 메뉴가 없다.
        bool current = sameExe && ShellIntegration.IsShellExtensionCurrent();

        if (!registered)
            ShellStatusText.Text = L.T("등록되어 있지 않습니다. 등록하면 파일/폴더 우클릭으로 바로 압축하고 풀 수 있습니다.");
        else if (sameExe && !current)
            ShellStatusText.Text = L.T("등록됨 · {0}", registeredExe) + "\n" +
                                   L.T("드래그 앤 드롭 메뉴는 등록되어 있지 않습니다. [다시 등록]을 누르면 추가합니다.");
        else if (current)
            ShellStatusText.Text = L.T("등록됨 · {0}", registeredExe) + "\n" +
                                   L.T("Windows 11에서는 우클릭 → \"더 많은 옵션 표시\" 안에 있습니다.");
        else
            // exe를 옮겼거나 새로 배포한 경우: 메뉴가 예전 위치의 exe를 실행한다.
            ShellStatusText.Text = L.T("다른 위치의 exe로 등록되어 있습니다 · {0}", registeredExe) + "\n" +
                                   (File.Exists(registeredExe) ? "" : L.T("그 파일은 지금 없어서 우클릭 메뉴가 동작하지 않습니다.") + " ") +
                                   L.T("[다시 등록]을 누르면 지금 실행 중인 exe로 바꿉니다.");

        RegisterButton.Content = registered && !current ? L.T("다시 등록") : L.T("등록");
        RegisterButton.Classes.Set("accent", registered && !current);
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
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = L.T("압축할 파일 선택"), AllowMultiple = true });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0) new CompressWindow(paths).Show();
    }

    private async void OnCompressFolder(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("압축할 폴더 선택"), AllowMultiple = true });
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
            Title = L.T("압축 파일 선택"),
            FileTypeFilter = [ExtractWindow.ArchiveFileType, FilePickerFileTypes.All],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private void OnRegister(object? sender, RoutedEventArgs e)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            ShowMessage(ShellIntegration.RegisterAndDescribe());
        }
        catch (Exception ex)
        {
            ShowMessage(L.T("등록 실패: {0}", ex.Message));
        }
        UpdateShellStatus();
    }

    private void OnUnregister(object? sender, RoutedEventArgs e)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            ShellIntegration.Unregister();
            ShowMessage(L.T("탐색기 우클릭 메뉴를 해제했습니다."));
        }
        catch (Exception ex)
        {
            ShowMessage(L.T("해제 실패: {0}", ex.Message));
        }
        UpdateShellStatus();
    }
}
