using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using WinZstdFirst.Core;

namespace WinZstdFirst.App.Views;

/// <summary>옵션을 지정해서 압축하는 창.</summary>
public partial class CompressWindow : Window
{
    private readonly ObservableCollection<string> _sources = [];
    private bool _outputEdited; // 사용자가 출력 경로를 직접 고쳤으면 자동 갱신하지 않는다.
    private bool _settingOutput;

    private readonly string? _outputDirectory; // 기본 저장 폴더(드래그 앤 드롭의 "여기에"). null이면 원본 옆.

    public CompressWindow() : this([]) { }

    internal CompressWindow(IReadOnlyList<string> sources, string? outputDirectory = null)
    {
        _outputDirectory = outputDirectory;
        InitializeComponent();
        SourceList.ItemsSource = _sources;
        MultiThreadBox.Content = L.T("멀티스레드 압축 (논리 코어 {0}개)", Environment.ProcessorCount);

        LevelSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty) UpdateLevelText();
        };
        UpdateLevelText();

        OutputBox.TextChanged += (_, _) =>
        {
            if (!_settingOutput) _outputEdited = true;
        };

        AddSources(sources);
    }

    private void UpdateLevelText()
    {
        int level = (int)LevelSlider.Value;
        string label = level switch
        {
            <= 2 => L.T("빠름"),
            <= 5 => L.T("기본"),
            <= 12 => L.T("높음"),
            <= 18 => L.T("매우 높음"),
            _ => L.T("최대 (느림)"),
        };
        LevelText.Text = $"{level} · {label}";
    }

    private void AddSources(IEnumerable<string> paths)
    {
        foreach (var p in paths.Select(Path.GetFullPath))
            if (!_sources.Contains(p, StringComparer.OrdinalIgnoreCase)) _sources.Add(p);
        UpdateDefaultOutput();
    }

    private void UpdateDefaultOutput()
    {
        if (_outputEdited || _sources.Count == 0) return;
        SetOutput(ArchiveNaming.GetQuickArchivePath(_sources, _outputDirectory));
    }

    private void SetOutput(string path)
    {
        _settingOutput = true;
        OutputBox.Text = path;
        _settingOutput = false;
    }

    private async void OnAddFiles(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("압축할 파일 선택"),
            AllowMultiple = true,
        });
        AddSources(files.Select(f => f.TryGetLocalPath()).OfType<string>());
    }

    private async void OnAddFolder(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = L.T("압축할 폴더 선택"),
            AllowMultiple = true,
        });
        AddSources(folders.Select(f => f.TryGetLocalPath()).OfType<string>());
    }

    private void OnRemove(object? sender, RoutedEventArgs e)
    {
        foreach (var item in SourceList.SelectedItems?.Cast<string>().ToList() ?? [])
            _sources.Remove(item);
    }

    private async void OnBrowseOutput(object? sender, RoutedEventArgs e)
    {
        string? current = OutputBox.Text;
        IStorageFolder? startFolder = null;
        if (!string.IsNullOrWhiteSpace(current) && Path.GetDirectoryName(current) is { } dir && Directory.Exists(dir))
            startFolder = await StorageProvider.TryGetFolderFromPathAsync(dir);

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T("압축 파일 저장 위치"),
            SuggestedFileName = string.IsNullOrWhiteSpace(current) ? null : Path.GetFileName(current),
            SuggestedStartLocation = startFolder,
            ShowOverwritePrompt = false, // 덮어쓰기 확인은 압축 시작 시 직접 한다.
            FileTypeChoices =
            [
                new FilePickerFileType(L.T("tar.zst 압축 파일")) { Patterns = ["*.tar.zst"] },
            ],
        });
        if (file?.TryGetLocalPath() is { } path)
        {
            if (ArchiveNaming.GetArchiveExtension(path) is null)
                path += ArchiveNaming.Extension;
            OutputBox.Text = path; // 사용자가 고른 경로 → _outputEdited = true
        }
    }

    private async void OnCompress(object? sender, RoutedEventArgs e)
    {
        if (_sources.Count == 0)
        {
            await Dialogs.ShowMessageAsync(this, L.T("압축"), L.T("압축할 항목을 추가하세요."));
            return;
        }

        string output = (OutputBox.Text ?? "").Trim().Trim('"');
        if (output.Length == 0)
        {
            await Dialogs.ShowMessageAsync(this, L.T("압축"), L.T("저장 위치를 지정하세요."));
            return;
        }

        try
        {
            output = Path.GetFullPath(output);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            await Dialogs.ShowMessageAsync(this, L.T("압축"), L.T("저장 경로가 올바르지 않습니다.") + "\n" + ex.Message);
            return;
        }

        if (Path.GetDirectoryName(output) is not { } outDir || !Directory.Exists(outDir))
        {
            await Dialogs.ShowMessageAsync(this, L.T("압축"), L.T("저장할 폴더가 없습니다.") + "\n" + Path.GetDirectoryName(output));
            return;
        }

        bool overwrite = false;
        if (Directory.Exists(output))
        {
            await Dialogs.ShowMessageAsync(this, L.T("압축"), L.T("같은 이름의 폴더가 있습니다. 다른 이름을 지정하세요.") + "\n" + output);
            return;
        }
        if (File.Exists(output))
        {
            int? choice = await Dialogs.ChooseAsync(this, L.T("같은 이름의 파일이 있습니다"),
                $"{output}\n\n" + L.T("어떻게 할까요?"), L.T("새 이름으로 저장"), L.T("덮어쓰기"), L.T("취소"));
            if (choice == 0) output = ArchiveNaming.GetUniquePath(output);
            else if (choice == 1) overwrite = true;
            else return;
        }

        var options = new CompressOptions
        {
            Level = (int)LevelSlider.Value,
            Threads = MultiThreadBox.IsChecked == true ? null : 0,
            // 0: 매번 묻기, 1: 모두 건너뛰기, 2: 압축 중단
            ContinueOnUnreadableFile = UnreadableCombo.SelectedIndex != 2,
            Overwrite = overwrite,
        };
        bool ask = UnreadableCombo.SelectedIndex == 0;

        new ProgressWindow(Operations.Compress(_sources.ToList(), output, options, ask), autoCloseOnCleanSuccess: false).Show();
        Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
