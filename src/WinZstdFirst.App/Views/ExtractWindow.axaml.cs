using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using WinZstdFirst.Core;

namespace WinZstdFirst.App.Views;

/// <summary>풀 위치·옵션을 지정해서 압축을 푸는 창.</summary>
public partial class ExtractWindow : Window
{
    internal static readonly FilePickerFileType ArchiveFileType = new("tar.zst 압축 파일")
    {
        Patterns = ["*.tar.zst", "*.tzst", "*.tar.zst.wze", "*.wze", "*.zst"],
    };

    private string? _archive;
    private bool _encrypted;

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
        SubfolderBox.Content = $"'{ArchiveNaming.GetArchiveBaseName(_archive)}' 폴더를 만들어 그 안에 풀기";

        try
        {
            var info = new FileInfo(_archive);
            _encrypted = TarZstArchive.IsEncrypted(_archive);
            ArchiveInfo.Text = $"{Format.Bytes(info.Length)} · {(_encrypted ? "암호화됨" : "암호 없음")}";
        }
        catch (Exception ex)
        {
            _encrypted = false;
            ArchiveInfo.Text = ex is ArchiveException ae ? ae.Message : ex.Message;
        }
        PasswordPanel.IsVisible = _encrypted;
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
            Title = "압축 파일 선택",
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
            Title = "풀 위치 선택",
            SuggestedStartLocation = start,
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) DestinationBox.Text = path;
    }

    private async void OnExtract(object? sender, RoutedEventArgs e)
    {
        if (_archive is null)
        {
            await Dialogs.ShowMessageAsync(this, "압축 풀기", "압축 파일을 선택하세요.");
            return;
        }

        string? dest = FinalDestination();
        if (dest is null)
        {
            await Dialogs.ShowMessageAsync(this, "압축 풀기", "풀 위치를 지정하세요.");
            return;
        }

        try
        {
            dest = Path.GetFullPath(dest);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            await Dialogs.ShowMessageAsync(this, "압축 풀기", $"풀 위치 경로가 올바르지 않습니다.\n{ex.Message}");
            return;
        }

        if (File.Exists(dest))
        {
            await Dialogs.ShowMessageAsync(this, "압축 풀기", $"같은 이름의 파일이 있어 폴더를 만들 수 없습니다.\n{dest}");
            return;
        }

        string? password = null;
        if (_encrypted)
        {
            password = PasswordBox.Text ?? "";
            bool ok;
            try
            {
                // 키 유도(PBKDF2)가 수백 ms 걸리므로 UI 스레드 밖에서 검증한다.
                string archive = _archive, pw = password;
                ok = pw.Length > 0 && await Task.Run(() => TarZstArchive.VerifyPassword(archive, pw));
            }
            catch (ArchiveException ex)
            {
                await Dialogs.ShowMessageAsync(this, "압축 풀기", ex.Message);
                return;
            }
            if (!ok)
            {
                await Dialogs.ShowMessageAsync(this, "압축 풀기", "암호가 올바르지 않습니다.");
                PasswordBox.Focus();
                return;
            }
        }

        ConflictAction? fixedAction = ConflictCombo.SelectedIndex switch
        {
            1 => ConflictAction.Overwrite,
            2 => ConflictAction.Rename,
            3 => ConflictAction.Skip,
            _ => null,
        };

        var op = Operations.Extract(_archive, dest, new ExtractOptions { Password = password }, fixedAction);
        new ProgressWindow(op, autoCloseOnCleanSuccess: false).Show();
        Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
