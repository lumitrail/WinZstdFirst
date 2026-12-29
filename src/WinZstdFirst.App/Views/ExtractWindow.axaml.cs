using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using WinZstdFirst.Core;

namespace WinZstdFirst.App.Views;

/// <summary>풀 위치·옵션을 지정해서 압축을 푸는 창.</summary>
public partial class ExtractWindow : Window
{
    internal static readonly FilePickerFileType ArchiveFileType = new(L.T("tar.zst 압축 파일"))
    {
        Patterns = ["*.tar.zst", "*.tzst", "*.zst", "*.zstd"],
    };

    private string? _archive;

    public ExtractWindow() : this(null) { }

    internal ExtractWindow(string? archive)
    {
        InitializeComponent();
        DestinationBox.TextChanged += (_, _) => UpdateFinalPath();
        SubfolderBox.IsCheckedChanged += (_, _) => UpdateFinalPath();
        if (archive is not null) SetArchive(archive);
    }

    private void SetArchive(string path)
    {
        _archive = Path.GetFullPath(path);
        ArchiveBox.Text = _archive;
        DestinationBox.Text = Path.GetDirectoryName(_archive);
        SubfolderBox.Content = L.T("'{0}' 폴더를 만들어 그 안에 풀기", ArchiveNaming.GetArchiveBaseName(_archive));

        try
        {
            string size = Format.Bytes(new FileInfo(_archive).Length);
            if (TarZstArchive.DetectKind(_archive) == ArchiveKind.SingleFile)
            {
                // 일반 .zst는 파일 하나뿐이라 폴더를 따로 만들 필요가 없다.
                ArchiveInfo.Text = $"{size} · " + L.T("파일 하나만 압축한 zst (tar 아님) → {0}", ArchiveNaming.GetSingleFileName(_archive));
                SubfolderBox.IsChecked = false;
            }
            else
            {
                ArchiveInfo.Text = size;
                SubfolderBox.IsChecked = true;
            }
        }
        catch (Exception ex)
        {
            ArchiveInfo.Text = ex.Message;
        }
        UpdateFinalPath();
    }

    private string? FinalDestination()
    {
        string dest = (DestinationBox.Text ?? "").Trim().Trim('"');
        if (dest.Length == 0 || _archive is null) return null;
        return SubfolderBox.IsChecked == true ? Path.Combine(dest, ArchiveNaming.GetArchiveBaseName(_archive)) : dest;
    }

    private void UpdateFinalPath()
    {
        string? final = FinalDestination();
        FinalPathText.Text = final is null ? "" : $"→ {final}";
    }

    private async void OnBrowseArchive(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("압축 파일 선택"),
            FileTypeFilter = [ArchiveFileType, FilePickerFileTypes.All],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) SetArchive(path);
    }

    private async void OnBrowseDestination(object? sender, RoutedEventArgs e)
    {
        IStorageFolder? start = null;
        if (DestinationBox.Text is { Length: > 0 } cur && Directory.Exists(cur))
            start = await StorageProvider.TryGetFolderFromPathAsync(cur);

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = L.T("풀 위치 선택"),
            SuggestedStartLocation = start,
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) DestinationBox.Text = path;
    }

    private async void OnExtract(object? sender, RoutedEventArgs e)
    {
        if (_archive is null)
        {
            await Dialogs.ShowMessageAsync(this, L.T("압축 풀기"), L.T("압축 파일을 선택하세요."));
            return;
        }

        string? dest = FinalDestination();
        if (dest is null)
        {
            await Dialogs.ShowMessageAsync(this, L.T("압축 풀기"), L.T("풀 위치를 지정하세요."));
            return;
        }

        try
        {
            dest = Path.GetFullPath(dest);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            await Dialogs.ShowMessageAsync(this, L.T("압축 풀기"), L.T("풀 위치 경로가 올바르지 않습니다.") + "\n" + ex.Message);
            return;
        }

        if (File.Exists(dest))
        {
            await Dialogs.ShowMessageAsync(this, L.T("압축 풀기"), L.T("같은 이름의 파일이 있어 폴더를 만들 수 없습니다.") + "\n" + dest);
            return;
        }

        ConflictAction? fixedAction = ConflictCombo.SelectedIndex switch
        {
            1 => ConflictAction.Overwrite,
            2 => ConflictAction.Rename,
            3 => ConflictAction.Skip,
            _ => null,
        };

        var op = Operations.Extract(_archive, dest, new ExtractOptions(), fixedAction);
        new ProgressWindow(op, autoCloseOnCleanSuccess: false).Show();
        Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
