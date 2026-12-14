using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using WinZstdFirst.Core;

namespace WinZstdFirst.App.Views;

/// <summary>압축/해제 작업을 실행하고 진행률·결과·오류를 보여주는 창.</summary>
public partial class ProgressWindow : Window
{
    private readonly ArchiveOperation? _operation;
    private readonly bool _autoCloseOnCleanSuccess;
    private readonly CancellationTokenSource _cts = new();
    private readonly Stopwatch _elapsed = new();
    private bool _running;
    private bool _closeRequested;
    private string? _revealPath;
    private bool _revealSelectsFile;

    // XAML 로더/디자이너용
    public ProgressWindow() => InitializeComponent();

    /// <param name="autoCloseOnCleanSuccess">경고 없이 성공하면 창을 자동으로 닫는다(빠른 압축/해제용).</param>
    internal ProgressWindow(ArchiveOperation operation, bool autoCloseOnCleanSuccess) : this()
    {
        _operation = operation;
        _autoCloseOnCleanSuccess = autoCloseOnCleanSuccess;
        Opened += async (_, _) => await RunAsync();
        Closing += OnClosing;
    }

    private async Task RunAsync()
    {
        if (_operation is null) return;
        _running = true;
        _elapsed.Start();

        // Progress<T>는 생성된 스레드(UI)의 동기화 컨텍스트로 콜백한다.
        var progress = new Progress<ArchiveProgress>(OnProgress);
        var context = new OperationContext(this, progress, text => HeaderText.Text = text, _cts.Token);

        try
        {
            // 작업 본문(암호 키 유도 등 무거운 동기 코드 포함)이 UI를 막지 않도록 스레드 풀에서 돌린다.
            var outcome = await Task.Run(() => _operation(context));
            if (outcome is null) _closeRequested = true; // 시작 전에 사용자가 취소
            else ShowOutcome(outcome);
        }
        catch (OperationCanceledException)
        {
            ShowFinal("취소됨", "작업을 취소했습니다. 만들던 파일은 삭제했습니다.", [], isError: false);
        }
        catch (ArchiveException ex)
        {
            ShowFinal("실패", ex.Message, [], isError: true);
        }
        catch (Exception ex)
        {
            ShowFinal("예상치 못한 오류", ex.Message, [ex.ToString()], isError: true);
        }
        finally
        {
            _running = false;
            _elapsed.Stop();
        }

        if (_closeRequested) Close();
    }

    private void OnProgress(ArchiveProgress p)
    {
        if (p.TotalBytes > 0)
        {
            Bar.IsIndeterminate = false;
            Bar.Value = p.Fraction;
        }
        CurrentText.Text = p.CurrentItem ?? "";

        double seconds = _elapsed.Elapsed.TotalSeconds;
        string speed = seconds > 0.5 ? $" · {Format.Bytes((long)(p.ProcessedBytes / seconds))}/s" : "";
        string remaining = "";
        if (seconds > 2 && p.Fraction is > 0.01 and < 1)
            remaining = $" · 남은 시간 약 {Format.Duration(TimeSpan.FromSeconds(seconds / p.Fraction - seconds))}";
        StatsText.Text = $"{Format.Bytes(p.ProcessedBytes)} / {Format.Bytes(p.TotalBytes)}{speed}{remaining}";
    }

    private void ShowOutcome(OperationOutcome outcome)
    {
        _revealPath = outcome.RevealPath;
        _revealSelectsFile = outcome.RevealSelectsFile;

        if (_autoCloseOnCleanSuccess && outcome.Details.Count == 0)
        {
            _closeRequested = true; // RunAsync 끝에서 닫는다(실행 중엔 OnClosing이 닫기를 막으므로).
            return;
        }
        ShowFinal(outcome.Title, outcome.Summary, outcome.Details, isError: false);
        RevealButton.IsVisible = _revealPath is not null;
    }

    private void ShowFinal(string header, string summary, IReadOnlyList<string> details, bool isError)
    {
        HeaderText.Text = header;
        Bar.IsIndeterminate = false;
        Bar.Value = isError ? 0 : 1;
        CurrentText.IsVisible = false;
        SummaryText.Text = summary;
        SummaryText.IsVisible = true;
        if (details.Count > 0)
        {
            DetailsList.ItemsSource = details;
            DetailsList.IsVisible = true;
        }
        CancelButton.IsVisible = false;
        CloseButton.IsVisible = true;
        if (isError) Title = "WinZstdFirst - 오류";
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        // 실행 중에 닫으면 취소 요청 후, 정리가 끝나면 닫는다.
        if (_running)
        {
            e.Cancel = true;
            _closeRequested = true;
            _cts.Cancel();
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        HeaderText.Text = "취소하는 중...";
        _cts.Cancel();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private void OnReveal(object? sender, RoutedEventArgs e)
    {
        if (_revealPath is null) return;
        Shell.Reveal(_revealPath, _revealSelectsFile);
    }
}
