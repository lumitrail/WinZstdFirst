using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using WinZstdFirst.Core;

namespace WinZstdFirst.App.Views;

/// <summary>DataGrid 한 줄.</summary>
public sealed class EntryRow(ArchiveEntryInfo info)
{
    public string Name { get; } = info.Name;
    public ArchiveEntryKind Kind { get; } = info.Kind;
    public long Size { get; } = info.Size;
    public DateTimeOffset Modified { get; } = info.Modified;
    public string SizeText => Kind == ArchiveEntryKind.Directory ? "" : Format.Bytes(Size);
    public string ModifiedText => Format.Date(Modified);

    public string KindText => Kind switch
    {
        ArchiveEntryKind.File => "파일",
        ArchiveEntryKind.Directory => "폴더",
        ArchiveEntryKind.SymbolicLink => "링크",
        ArchiveEntryKind.HardLink => "하드 링크",
        _ => "기타",
    };
}

/// <summary>여러 항목을 한 번에 추가하고 Reset 알림을 한 번만 보내는 컬렉션(대량 목록용).</summary>
internal sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    public void AddRange(IEnumerable<T> items)
    {
        foreach (var item in items) Items.Add(item);
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

/// <summary>
/// 아카이브 내용 탐색기. tar에는 목차가 없어서 전체를 풀며 읽는다(디스크에는 쓰지 않음).
/// 읽는 동안에도 목록이 조금씩 채워진다.
/// </summary>
public partial class ExplorerWindow : Window
{
    private readonly string _archive = "";
    private readonly BulkObservableCollection<EntryRow> _rows = [];
    private readonly DataGridCollectionView _view;
    private readonly CancellationTokenSource _cts = new();
    private string? _password;

    public ExplorerWindow() : this("") { }

    internal ExplorerWindow(string archive)
    {
        InitializeComponent();
        _view = new DataGridCollectionView(_rows);
        EntryGrid.ItemsSource = _view;
        EntryGrid.SelectionChanged += (_, _) =>
            ExtractSelectedButton.IsEnabled = ExtractAllButton.IsEnabled && EntryGrid.SelectedItems.Count > 0;
        SearchBox.TextChanged += (_, _) => ApplyFilter();
        Closing += (_, _) => _cts.Cancel();

        if (archive.Length == 0) return;
        _archive = Path.GetFullPath(archive);
        ArchiveText.Text = _archive;
        Title = $"{Path.GetFileName(_archive)} - tar.zst 내용 보기";
        Opened += async (_, _) => await LoadAsync();
    }

    private void ApplyFilter()
    {
        string text = SearchBox.Text?.Trim() ?? "";
        _view.Filter = text.Length == 0 ? null : o => ((EntryRow)o).Name.Contains(text, StringComparison.OrdinalIgnoreCase);
        _view.Refresh();
    }

    private async Task LoadAsync()
    {
        try
        {
            if (await Task.Run(() => TarZstArchive.IsEncrypted(_archive)))
            {
                _password = await AskPasswordAsync();
                if (_password is null)
                {
                    Close();
                    return;
                }
            }
        }
        catch (ArchiveException ex)
        {
            StatusText.Text = "열 수 없습니다.";
            await Dialogs.ShowMessageAsync(this, "열기 실패", ex.Message);
            return;
        }

        var queue = new ConcurrentQueue<EntryRow>();
        void Flush()
        {
            if (queue.IsEmpty) return;
            var batch = new List<EntryRow>();
            while (queue.TryDequeue(out var row)) batch.Add(row);
            _rows.AddRange(batch);
            StatusText.Text = $"읽는 중... {_rows.Count:N0}개 항목";
        }

        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Flush());
        timer.Start();
        var progress = new Progress<ArchiveProgress>(p => LoadBar.Value = p.Fraction);
        string archive = _archive;
        string? password = _password;
        var token = _cts.Token;

        try
        {
            StatusText.Text = "읽는 중...";
            await Task.Run(async () =>
            {
                await foreach (var entry in TarZstArchive.ListAsync(archive, password, progress, token))
                    queue.Enqueue(new EntryRow(entry));
            }, token);

            Flush();
            LoadBar.Value = 1;
            int files = _rows.Count(r => r.Kind == ArchiveEntryKind.File);
            int dirs = _rows.Count(r => r.Kind == ArchiveEntryKind.Directory);
            long total = _rows.Where(r => r.Kind == ArchiveEntryKind.File).Sum(r => r.Size);
            StatusText.Text = $"파일 {files:N0}개, 폴더 {dirs:N0}개 · 원본 합계 {Format.Bytes(total)} · 압축 파일 {Format.Bytes(new FileInfo(_archive).Length)}";
            ExtractAllButton.IsEnabled = true;
        }
        catch (OperationCanceledException)
        {
            // 창 닫힘
        }
        catch (ArchiveException ex)
        {
            Flush();
            StatusText.Text = $"읽다가 오류가 났습니다 (여기까지 {_rows.Count:N0}개 항목).";
            await Dialogs.ShowMessageAsync(this, "읽기 실패", ex.Message);
        }
        finally
        {
            timer.Stop();
        }
    }

    private async Task<string?> AskPasswordAsync()
    {
        string message = $"{Path.GetFileName(_archive)}\n암호를 입력하세요.";
        while (true)
        {
            string? pw = await Dialogs.PromptPasswordAsync(this, "암호가 필요합니다", message);
            if (pw is null) return null;
            string archive = _archive;
            if (pw.Length > 0 && await Task.Run(() => TarZstArchive.VerifyPassword(archive, pw))) return pw;
            message = $"{Path.GetFileName(_archive)}\n암호가 올바르지 않습니다. 다시 입력하세요.";
        }
    }

    private async void OnExtractSelected(object? sender, RoutedEventArgs e)
    {
        var selected = EntryGrid.SelectedItems.OfType<EntryRow>().ToList();
        if (selected.Count == 0) return;

        var names = selected.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        var prefixes = selected.Where(r => r.Kind == ArchiveEntryKind.Directory)
            .Select(r => r.Name.EndsWith('/') ? r.Name : r.Name + "/")
            .ToList();
        // 폴더를 고르면 그 아래 항목도 함께 푼다. 원래 폴더 구조는 유지한다.
        bool Filter(string name) => names.Contains(name) || prefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal));

        await StartExtract(Filter);
    }

    private async void OnExtractAll(object? sender, RoutedEventArgs e) => await StartExtract(null);

    private async Task StartExtract(Func<string, bool>? filter)
    {
        var start = await StorageProvider.TryGetFolderFromPathAsync(Path.GetDirectoryName(_archive)!);
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "풀 위치 선택",
            SuggestedStartLocation = start,
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } dest) return;

        var op = Operations.Extract(_archive, dest, new ExtractOptions { Password = _password, EntryFilter = filter }, null);
        new ProgressWindow(op, autoCloseOnCleanSuccess: false).Show();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
