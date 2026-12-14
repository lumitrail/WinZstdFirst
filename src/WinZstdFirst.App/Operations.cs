using Avalonia.Controls;
using Avalonia.Threading;
using WinZstdFirst.App.Views;
using WinZstdFirst.Core;

namespace WinZstdFirst.App;

/// <summary>작업 결과. ProgressWindow가 표시한다.</summary>
internal sealed record OperationOutcome(string Title, string Summary, IReadOnlyList<string> Details, string? RevealPath, bool RevealSelectsFile);

/// <summary>
/// 진행 창에서 백그라운드 스레드로 실행되는 작업. null을 돌려주면 "시작 전에 사용자가 취소"한 것이다.
/// </summary>
internal delegate Task<OperationOutcome?> ArchiveOperation(OperationContext context);

/// <summary>작업이 진행 창(UI)과 소통하는 통로. 작업 스레드에서 호출해도 안전하다.</summary>
internal sealed class OperationContext(Window owner, IProgress<ArchiveProgress> progress, Action<string> setHeader, CancellationToken token)
{
    public IProgress<ArchiveProgress> Progress => progress;
    public CancellationToken CancellationToken => token;

    public void SetHeader(string text) => Dispatcher.UIThread.Post(() => setHeader(text));

    public Task<int?> ChooseAsync(string title, string message, params string[] buttons) =>
        Dispatcher.UIThread.InvokeAsync(() => Dialogs.ChooseAsync(owner, title, message, buttons));

    public Task<string?> PromptPasswordAsync(string title, string message) =>
        Dispatcher.UIThread.InvokeAsync(() => Dialogs.PromptPasswordAsync(owner, title, message));

    public ConflictHandler ConflictHandler => (conflict, _) =>
        new ValueTask<ConflictResolution>(Dispatcher.UIThread.InvokeAsync(() => Dialogs.ShowConflictAsync(owner, conflict)));
}

/// <summary>UI 흐름별 작업 정의(빠른 압축/해제, 설정 창에서 시작하는 압축/해제).</summary>
internal static class Operations
{
    public static ArchiveOperation QuickCompress(IReadOnlyList<string> sources) => async ctx =>
    {
        string output = ArchiveNaming.GetQuickArchivePath(sources, encrypted: false);
        bool overwrite = false;

        if (File.Exists(output) || Directory.Exists(output))
        {
            int? choice = await ctx.ChooseAsync("같은 이름의 압축 파일이 있습니다",
                $"{output}\n\n어떻게 할까요?", "새 이름으로 저장", "덮어쓰기", "취소");
            switch (choice)
            {
                case 0:
                    output = ArchiveNaming.GetUniquePath(output);
                    break;
                case 1 when !Directory.Exists(output):
                    overwrite = true;
                    break;
                case 1:
                    output = ArchiveNaming.GetUniquePath(output); // 같은 이름의 "폴더"는 덮어쓸 수 없다.
                    break;
                default:
                    return null;
            }
        }

        return await RunCompress(ctx, sources, output, new CompressOptions { Overwrite = overwrite });
    };

    public static ArchiveOperation Compress(IReadOnlyList<string> sources, string output, CompressOptions options) =>
        ctx => RunCompress(ctx, sources, output, options);

    private static async Task<OperationOutcome?> RunCompress(OperationContext ctx, IReadOnlyList<string> sources,
        string output, CompressOptions options)
    {
        ctx.SetHeader($"압축 중: {Path.GetFileName(output)}");
        var r = await TarZstArchive.CompressAsync(sources, output, options, ctx.Progress, ctx.CancellationToken);

        double ratio = r.UncompressedBytes == 0 ? 0 : (double)r.ArchiveBytes / r.UncompressedBytes;
        var details = r.Skipped.Select(s => $"[건너뜀] {s.Path} — {s.Reason}").ToList();
        return new OperationOutcome(
            "압축 완료",
            $"{Path.GetFileName(r.ArchivePath)}\n파일 {r.FileCount:N0}개, 폴더 {r.DirectoryCount:N0}개 · " +
            $"{Format.Bytes(r.UncompressedBytes)} → {Format.Bytes(r.ArchiveBytes)} ({ratio:P0})",
            details,
            r.ArchivePath,
            RevealSelectsFile: true);
    }

    public static ArchiveOperation QuickExtract(string archive) => async ctx =>
    {
        string? password = await AskPasswordIfNeeded(ctx, archive);
        if (ReferenceEquals(password, Cancelled)) return null;

        string dest = ArchiveNaming.GetQuickExtractDirectory(archive);
        if (File.Exists(dest))
        {
            dest = ArchiveNaming.GetUniquePath(dest);
        }
        else if (Directory.Exists(dest))
        {
            int? choice = await ctx.ChooseAsync("폴더가 이미 있습니다",
                $"{dest}\n\n이미 있는 폴더입니다. 어떻게 할까요?",
                "새 폴더에 풀기", "기존 폴더에 풀기", "취소");
            switch (choice)
            {
                case 0: dest = ArchiveNaming.GetUniquePath(dest); break;
                case 1: break;
                default: return null;
            }
        }

        return await RunExtract(ctx, archive, dest, new ExtractOptions { Password = password }, ctx.ConflictHandler);
    };

    public static ArchiveOperation Extract(string archive, string destination, ExtractOptions options, ConflictAction? fixedConflictAction) =>
        ctx =>
        {
            ConflictHandler handler = fixedConflictAction is { } fixedAction
                ? (_, _) => ValueTask.FromResult(new ConflictResolution(fixedAction, ApplyToAll: true))
                : ctx.ConflictHandler;
            return RunExtract(ctx, archive, destination, options, handler);
        };

    private static async Task<OperationOutcome?> RunExtract(OperationContext ctx, string archive, string dest,
        ExtractOptions options, ConflictHandler handler)
    {
        ctx.SetHeader($"압축 푸는 중: {Path.GetFileName(archive)}");
        bool created = !Directory.Exists(dest);
        try
        {
            var r = await TarZstArchive.ExtractAsync(archive, dest, options, handler, ctx.Progress, ctx.CancellationToken);
            var details = r.Skipped.Select(s => $"[건너뜀] {s.Path} — {s.Reason}")
                .Concat(r.Warnings.Select(w => $"[알림] {w}"))
                .ToList();
            return new OperationOutcome(
                "압축 풀기 완료",
                $"{r.DestinationDirectory}\n파일 {r.FileCount:N0}개, 폴더 {r.DirectoryCount:N0}개 · {Format.Bytes(r.ExtractedBytes)}",
                details,
                r.DestinationDirectory,
                RevealSelectsFile: false);
        }
        catch
        {
            // 이번에 새로 만든 폴더가 비어 있으면 지운다(실패/취소 후 빈 폴더가 남지 않도록).
            if (created) TryDeleteEmptyDirectory(dest);
            throw;
        }
    }

    /// <summary>암호가 필요한 아카이브면 맞는 암호를 받을 때까지 묻는다.</summary>
    /// <returns>암호(없으면 null) 또는 사용자가 취소하면 <see cref="Cancelled"/>.</returns>
    public static async Task<string?> AskPasswordIfNeeded(OperationContext ctx, string archive)
    {
        if (!TarZstArchive.IsEncrypted(archive)) return null;

        string message = $"{Path.GetFileName(archive)}\n암호를 입력하세요.";
        while (true)
        {
            string? pw = await ctx.PromptPasswordAsync("암호가 필요합니다", message);
            if (pw is null) return Cancelled;
            if (pw.Length > 0 && TarZstArchive.VerifyPassword(archive, pw)) return pw;
            message = $"{Path.GetFileName(archive)}\n암호가 올바르지 않습니다. 다시 입력하세요.";
        }
    }

    /// <summary>암호 입력 취소를 나타내는 표식(참조 비교용).</summary>
    public static readonly string Cancelled = new("\0cancelled".ToCharArray());

    private static void TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                Directory.Delete(path);
        }
        catch
        {
            // 정리 실패는 무시
        }
    }
}
