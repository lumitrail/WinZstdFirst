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

    public ConflictHandler ConflictHandler => (conflict, _) =>
        new ValueTask<ConflictResolution>(Dispatcher.UIThread.InvokeAsync(() => Dialogs.ShowConflictAsync(owner, conflict)));

    /// <summary>압축 중 읽을 수 없는 파일/폴더를 만나면 사용자에게 묻는다. 창을 닫으면 작업 취소.</summary>
    public UnreadableHandler UnreadableHandler => async (item, _) =>
    {
        string what = item.IsDirectory ? L.T("폴더를 읽을 수 없습니다") : L.T("파일을 읽을 수 없습니다");
        int? choice = await ChooseAsync(what, $"{item.Path}\n\n{item.Reason}\n\n" + L.T("어떻게 할까요?"),
            L.T("건너뛰기"), L.T("모두 건너뛰기"), L.T("다시 시도"), L.T("작업 취소"));
        return choice switch
        {
            0 => new UnreadableResolution(UnreadableAction.Skip),
            1 => new UnreadableResolution(UnreadableAction.Skip, ApplyToAll: true),
            2 => new UnreadableResolution(UnreadableAction.Retry),
            _ => new UnreadableResolution(UnreadableAction.Cancel),
        };
    };
}

/// <summary>UI 흐름별 작업 정의(빠른 압축/해제, 설정 창에서 시작하는 압축/해제).</summary>
internal static class Operations
{
    /// <param name="outputDirectory">압축 파일을 둘 폴더. null이면 원본이 있는 폴더.</param>
    public static ArchiveOperation QuickCompress(IReadOnlyList<string> sources, string? outputDirectory = null) => async ctx =>
    {
        string output = ArchiveNaming.GetQuickArchivePath(sources, outputDirectory);
        bool overwrite = false;

        if (File.Exists(output) || Directory.Exists(output))
        {
            int? choice = await ctx.ChooseAsync(L.T("같은 이름의 압축 파일이 있습니다"),
                $"{output}\n\n" + L.T("어떻게 할까요?"), L.T("새 이름으로 저장"), L.T("덮어쓰기"), L.T("취소"));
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

        return await RunCompress(ctx, sources, output, new CompressOptions { Overwrite = overwrite }, ctx.UnreadableHandler);
    };

    /// <param name="askOnUnreadable">true면 읽을 수 없는 파일마다 묻고, false면 <see cref="CompressOptions.ContinueOnUnreadableFile"/>을 따른다.</param>
    public static ArchiveOperation Compress(IReadOnlyList<string> sources, string output, CompressOptions options, bool askOnUnreadable) =>
        ctx => RunCompress(ctx, sources, output, options, askOnUnreadable ? ctx.UnreadableHandler : null);

    private static async Task<OperationOutcome?> RunCompress(OperationContext ctx, IReadOnlyList<string> sources,
        string output, CompressOptions options, UnreadableHandler? onUnreadable)
    {
        ctx.SetHeader(L.T("압축 중: {0}", Path.GetFileName(output)));
        var r = await TarZstArchive.CompressAsync(sources, output, options, onUnreadable, ctx.Progress, ctx.CancellationToken);

        double ratio = r.UncompressedBytes == 0 ? 0 : (double)r.ArchiveBytes / r.UncompressedBytes;
        var details = r.Skipped.Select(s => L.T("[건너뜀] {0} — {1}", s.Path, s.Reason)).ToList();
        return new OperationOutcome(
            L.T("압축 완료"),
            $"{Path.GetFileName(r.ArchivePath)}\n" + L.T("파일 {0:N0}개, 폴더 {1:N0}개", r.FileCount, r.DirectoryCount) + " · " +
            $"{Format.Bytes(r.UncompressedBytes)} → {Format.Bytes(r.ArchiveBytes)} ({ratio:P0})",
            details,
            r.ArchivePath,
            RevealSelectsFile: true);
    }

    /// <param name="targetDirectory">풀 곳의 기준 폴더. null이면 압축 파일이 있는 폴더.</param>
    /// <param name="intoNamedFolder">
    /// true면 기준 폴더 아래에 압축 파일 이름의 폴더를 만들어 푼다. false면 기준 폴더에 바로 푼다
    /// (드래그 앤 드롭의 "여기에 풀기". 같은 이름의 파일이 있으면 충돌 대화상자가 묻는다).
    /// </param>
    public static ArchiveOperation QuickExtract(string archive, string? targetDirectory = null, bool intoNamedFolder = true) => async ctx =>
    {
        string baseDirectory = targetDirectory is not null
            ? Path.GetFullPath(targetDirectory)
            : Path.GetDirectoryName(Path.GetFullPath(archive))!;

        // 일반 .zst(tar 아님)는 파일 하나뿐이라 폴더를 만들지 않고 기준 폴더에 바로 푼다.
        // 같은 이름의 파일이 있으면 충돌 대화상자가 묻는다.
        if (!intoNamedFolder || TarZstArchive.DetectKind(archive) == ArchiveKind.SingleFile)
            return await RunExtract(ctx, archive, baseDirectory, new ExtractOptions(), ctx.ConflictHandler, hoistName: null);

        string dest = ArchiveNaming.GetQuickExtractDirectory(archive, targetDirectory);
        if (File.Exists(dest))
        {
            dest = ArchiveNaming.GetUniquePath(dest);
        }
        else if (Directory.Exists(dest))
        {
            int? choice = await ctx.ChooseAsync(L.T("폴더가 이미 있습니다"),
                $"{dest}\n\n" + L.T("이미 있는 폴더입니다. 어떻게 할까요?"),
                L.T("새 폴더에 풀기"), L.T("기존 폴더에 풀기"), L.T("취소"));
            switch (choice)
            {
                case 0: dest = ArchiveNaming.GetUniquePath(dest); break;
                case 1: break;
                default: return null;
            }
        }

        // 압축 파일 안에 압축 파일과 같은 이름의 폴더 하나만 있으면 "이름\이름\*"이 되지 않게 한 단계 끌어올린다.
        return await RunExtract(ctx, archive, dest, new ExtractOptions(), ctx.ConflictHandler,
            hoistName: ArchiveNaming.GetArchiveBaseName(archive));
    };

    public static ArchiveOperation Extract(string archive, string destination, ExtractOptions options, ConflictAction? fixedConflictAction) =>
        ctx =>
        {
            ConflictHandler handler = fixedConflictAction is { } fixedAction
                ? (_, _) => ValueTask.FromResult(new ConflictResolution(fixedAction, ApplyToAll: true))
                : ctx.ConflictHandler;
            return RunExtract(ctx, archive, destination, options, handler, hoistName: null);
        };

    /// <param name="hoistName">
    /// null이 아니면: 새로 만든 대상 폴더 안에 이 이름의 폴더 하나만 풀렸을 때 그 내용을 대상 폴더 바로 아래로
    /// 끌어올린다(<see cref="SingleFolderHoist"/>). 원래 있던 폴더에 풀 때는 적용하지 않는다.
    /// </param>
    private static async Task<OperationOutcome?> RunExtract(OperationContext ctx, string archive, string dest,
        ExtractOptions options, ConflictHandler handler, string? hoistName)
    {
        ctx.SetHeader(L.T("압축 푸는 중: {0}", Path.GetFileName(archive)));
        bool created = !Directory.Exists(dest);
        try
        {
            var r = await TarZstArchive.ExtractAsync(archive, dest, options, handler, ctx.Progress, ctx.CancellationToken);
            var details = r.Skipped.Select(s => L.T("[건너뜀] {0} — {1}", s.Path, s.Reason))
                .Concat(r.Warnings.Select(w => L.T("[알림] {0}", w)))
                .ToList();

            string final = r.DestinationDirectory;
            if (hoistName is not null && created)
            {
                ctx.SetHeader(L.T("마무리 중..."));
                var hoist = await SingleFolderHoist.TryHoistAsync(final, hoistName);
                if (hoist.Outcome != HoistOutcome.NotApplicable) final = hoist.Path;
                if (hoist.Outcome == HoistOutcome.Failed)
                    details.Add(L.T("[알림] {0}", L.T("폴더를 한 단계 위로 옮기지 못해 그대로 두었습니다: {0}", hoist.Path)));
            }

            return new OperationOutcome(
                L.T("압축 풀기 완료"),
                $"{final}\n" + L.T("파일 {0:N0}개, 폴더 {1:N0}개", r.FileCount, r.DirectoryCount) +
                $" · {Format.Bytes(r.ExtractedBytes)}",
                details,
                final,
                RevealSelectsFile: false);
        }
        catch
        {
            // 이번에 새로 만든 폴더가 비어 있으면 지운다(실패/취소 후 빈 폴더가 남지 않도록).
            if (created) TryDeleteEmptyDirectory(dest);
            throw;
        }
    }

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
