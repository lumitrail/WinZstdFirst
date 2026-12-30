using System.Formats.Tar;
using System.Runtime.CompilerServices;
using WinZstdFirst.Core.IO;
using ZstdSharp;
using ZstdSharp.Unsafe;

namespace WinZstdFirst.Core;

/// <summary>
/// tar.zst 압축/해제/목록 진입점.
/// 모든 작업은 스트림 파이프라인으로 처리하며 중간 .tar 파일을 디스크에 만들지 않는다.
///   압축: 원본 파일 → TarWriter → zstd → 출력 파일
///   해제: 입력 파일 → zstd → TarReader → 대상 파일
/// </summary>
public static class TarZstArchive
{
    /// <summary>작업당 하나만 여는 스트림(압축 결과 파일, 해제할 압축 파일)의 버퍼 크기.</summary>
    private const int FileBufferSize = 1 << 20;

    /// <summary>
    /// 항목마다 여는 파일(압축할 원본, 풀어 쓰는 파일)에는 FileStream의 버퍼를 쓰지 않는다.
    /// FileStream은 열 때마다 버퍼를 새로 만들기 때문에, 1MB로 두면 작은 파일 수천 개에서 파일 수만큼
    /// 1MB 배열을 만들고 버리게 된다(785MB·7,460개 기준 7.5GB 할당, 전체 GC 약 900번).
    /// 복사에 쓰는 버퍼는 작업당 하나를 빌려 계속 쓴다.
    /// </summary>
    private const int PerEntryFileBufferSize = 0;

    private const int CopyBufferSize = 1 << 20;

    /// <summary>압축에서 tar 출력과 zstd 사이에 쌓아 둘 수 있는 블록 수(블록 하나가 1MB). <see cref="HandoffStream"/> 참고.</summary>
    private const int HandoffMaxBlocks = 16;

    #region 압축

    private sealed record PlanItem(string FullPath, string EntryName, bool IsDirectory, long Length, DateTime LastWriteUtc);

    public static async Task<CompressResult> CompressAsync(
        IReadOnlyList<string> sources,
        string archivePath,
        CompressOptions? options = null,
        UnreadableHandler? onUnreadable = null,
        IProgress<ArchiveProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new CompressOptions();
        if (sources.Count == 0) throw new ArgumentException("압축 대상이 없습니다.", nameof(sources));
        if (options.Level is < CompressOptions.MinLevel or > CompressOptions.MaxLevel)
            throw new ArgumentOutOfRangeException(nameof(options), $"압축 레벨은 {CompressOptions.MinLevel}~{CompressOptions.MaxLevel} 사이여야 합니다.");

        string archiveFull = Path.GetFullPath(archivePath);
        string? archiveDir = Path.GetDirectoryName(archiveFull);
        if (archiveDir is null || !Directory.Exists(archiveDir))
            throw new ArchiveException(ArchiveErrorKind.DestinationNotFound, archiveDir ?? archiveFull);
        if (Directory.Exists(archiveFull) || (File.Exists(archiveFull) && !options.Overwrite))
            throw new ArchiveException(ArchiveErrorKind.DestinationExists, archiveFull);

        var skipped = new List<SkippedItem>();
        var unreadable = new UnreadablePolicy(options, onUnreadable, skipped, cancellationToken);
        var plan = await Task.Run(() => BuildPlan(sources, archiveFull, unreadable, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        var tracker = new ProgressTracker(progress, plan.Sum(p => p.Length));

        FileStream output;
        try
        {
            output = new FileStream(archiveFull, options.Overwrite ? FileMode.Create : FileMode.CreateNew,
                FileAccess.Write, FileShare.None, FileBufferSize);
        }
        catch (Exception ex)
        {
            throw ArchiveException.From(ex, archiveFull);
        }

        CompressionStream? zstd = null;
        HandoffStream? handoff = null;
        TarWriter? tar = null;
        int files = 0, dirs = 0;
        string? current = null;
        try
        {
            zstd = new CompressionStream(output, options.Level, leaveOpen: true);
            zstd.SetParameter(ZSTD_cParameter.ZSTD_c_checksumFlag, 1);
            ConfigureThreads(zstd, options.Threads);

            // 이 스레드는 파일을 읽어 tar로 묶는 일만 하고, zstd에 넘기고 결과 파일을 쓰는 일은 다른 스레드가 한다.
            handoff = new HandoffStream(zstd, CopyBufferSize, HandoffMaxBlocks);
            tar = new TarWriter(handoff, TarEntryFormat.Pax, leaveOpen: true);

            foreach (var item in plan)
            {
                cancellationToken.ThrowIfCancellationRequested();
                current = item.FullPath;
                tracker.CurrentItem = item.EntryName;

                if (item.IsDirectory)
                {
                    var dirEntry = new PaxTarEntry(TarEntryType.Directory, item.EntryName)
                    {
                        ModificationTime = item.LastWriteUtc,
                    };
                    await tar.WriteEntryAsync(dirEntry, cancellationToken).ConfigureAwait(false);
                    dirs++;
                }
                else
                {
                    // 여는 단계의 오류(잠김/권한/삭제됨)만 건너뛸 수 있다.
                    // 쓰는 도중의 오류는 tar 스트림이 깨지므로 전체 실패로 처리한다.
                    FileStream? source = null;
                    while (source is null)
                    {
                        try
                        {
                            source = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read,
                                FileShare.Read | FileShare.Delete, PerEntryFileBufferSize, FileOptions.SequentialScan);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            // 건너뛰기면 false, 다시 시도면 true. 중단이면 여기서 예외가 나간다.
                            if (!await unreadable.ShouldRetryAsync(item.FullPath, isDirectory: false, ex).ConfigureAwait(false))
                                break;
                        }
                    }
                    if (source is null)
                    {
                        tracker.Total -= item.Length;
                        continue;
                    }

                    await using (source.ConfigureAwait(false))
                    {
                        tracker.Total += source.Length - item.Length; // 계획 이후 크기가 바뀐 경우 보정
                        var counting = new CountingReadStream(source, tracker.Add, leaveOpen: true);
                        var fileEntry = new PaxTarEntry(TarEntryType.RegularFile, item.EntryName)
                        {
                            DataStream = counting,
                            ModificationTime = item.LastWriteUtc,
                        };
                        await tar.WriteEntryAsync(fileEntry, cancellationToken).ConfigureAwait(false);
                    }
                    files++;
                }

                tracker.ItemsDone++;
                tracker.Report(force: false);
            }

            current = archiveFull;
            await tar.DisposeAsync().ConfigureAwait(false);
            tar = null;
            await handoff.CompleteAsync().ConfigureAwait(false); // 받는 쪽이 전부 쓸 때까지 기다린다.
            handoff.Dispose();
            handoff = null;
            await zstd.DisposeAsync().ConfigureAwait(false);
            zstd = null;
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            long archiveBytes = output.Length;
            await output.DisposeAsync().ConfigureAwait(false);

            tracker.Report(force: true);
            return new CompressResult
            {
                ArchivePath = archiveFull,
                FileCount = files,
                DirectoryCount = dirs,
                UncompressedBytes = tracker.Processed,
                ArchiveBytes = archiveBytes,
                Skipped = skipped,
            };
        }
        catch (Exception ex)
        {
            // 실패/취소 시 만들다 만 아카이브는 지운다.
            // 받는 쪽 스레드를 먼저 멈춘다. 그래야 zstd와 결과 파일을 닫을 때 쓰는 중인 스레드가 없다.
            handoff?.Abort();
            if (handoff?.ConsumerError is { } consumerError)
            {
                // 결과 파일을 쓰다가 난 오류다. 읽고 있던 원본 파일이 아니라 결과 파일의 문제로 알린다.
                ex = consumerError;
                current = archiveFull;
            }
            SafeDispose(tar);
            SafeDispose(handoff);
            SafeDispose(zstd);
            SafeDispose(output);
            TryDeleteFile(archiveFull);

            if (ex is OperationCanceledException) throw;
            throw ArchiveException.From(ex, current);
        }
    }

    private static void ConfigureThreads(CompressionStream zstd, int? threads)
    {
        // 기본은 논리 코어 수다. 물리 코어 수로 줄여 봤더니 약 25% 느려지고 작은 파일에서는 CPU 시간도 줄지 않았다
        // (docs/DECISIONS.md 8절). 다른 프로그램에 대한 배려는 스레드 수가 아니라 낮은 우선순위로 한다(진행 창).
        int workers = threads ?? Environment.ProcessorCount;
        if (workers <= 1) return;
        try
        {
            zstd.SetParameter(ZSTD_cParameter.ZSTD_c_nbWorkers, workers);
        }
        catch (ZstdException)
        {
            // 멀티스레드를 지원하지 않는 빌드면 단일 스레드로 진행한다.
        }
    }

    /// <summary>
    /// 읽을 수 없는 원본(잠김·권한 없음·도중에 삭제됨)을 만났을 때 어떻게 할지 정한다.
    /// 처리기가 있으면 사용자에게 묻고, 없으면 <see cref="CompressOptions.ContinueOnUnreadableFile"/>을 따른다.
    /// </summary>
    private sealed class UnreadablePolicy(CompressOptions options, UnreadableHandler? handler,
        List<SkippedItem> skipped, CancellationToken ct)
    {
        private bool _skipAll;

        public List<SkippedItem> Skipped => skipped;

        /// <returns>다시 시도하면 true, 건너뛰면 false(건너뛴 목록에 기록). 중단이면 예외를 던진다.</returns>
        public async ValueTask<bool> ShouldRetryAsync(string path, bool isDirectory, Exception error)
        {
            string reason = ArchiveException.From(error).Message;

            if (handler is null)
            {
                if (!options.ContinueOnUnreadableFile) throw ArchiveException.From(error, path);
            }
            else if (!_skipAll)
            {
                var resolution = await handler(new UnreadableItem(path, isDirectory, reason), ct).ConfigureAwait(false);
                switch (resolution.Action)
                {
                    case UnreadableAction.Retry:
                        return true;
                    case UnreadableAction.Cancel:
                        throw new OperationCanceledException(ct);
                    default:
                        if (resolution.ApplyToAll) _skipAll = true;
                        break;
                }
            }

            skipped.Add(new SkippedItem(path, reason));
            return false;
        }

        /// <summary>동기 코드(계획 수립)용. 스레드 풀에서만 호출한다.</summary>
        public bool ShouldRetry(string path, bool isDirectory, Exception error) =>
            ShouldRetryAsync(path, isDirectory, error).AsTask().GetAwaiter().GetResult();
    }

    private static List<PlanItem> BuildPlan(IReadOnlyList<string> sources, string archiveFull, UnreadablePolicy unreadable,
        CancellationToken ct)
    {
        var plan = new List<PlanItem>();
        foreach (var src in sources)
        {
            string full = Path.GetFullPath(src);
            if (full.Length > 3) full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (string.Equals(full, archiveFull, StringComparison.OrdinalIgnoreCase))
                throw new ArchiveException(ArchiveErrorKind.DestinationExists, full,
                    message: L.T("압축 대상과 출력 파일이 같습니다.") + "\n" + L.T("경로: {0}", full));

            if (File.Exists(full))
            {
                var fi = new FileInfo(full);
                plan.Add(new PlanItem(full, fi.Name, false, fi.Length, fi.LastWriteTimeUtc));
            }
            else if (Directory.Exists(full))
            {
                var di = new DirectoryInfo(full);
                string name = di.Parent is null ? di.Name.TrimEnd(':', '\\', '/') : di.Name;
                plan.Add(new PlanItem(full, name + "/", true, 0, di.LastWriteTimeUtc));
                AddDirectory(di, name + "/", archiveFull, unreadable, plan, ct);
            }
            else
            {
                throw new ArchiveException(ArchiveErrorKind.SourceNotFound, full);
            }
        }
        return plan;
    }

    private static void AddDirectory(DirectoryInfo dir, string prefix, string archiveFull, UnreadablePolicy unreadable,
        List<PlanItem> plan, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var skipped = unreadable.Skipped;

        FileSystemInfo[]? children = null;
        while (children is null)
        {
            try
            {
                children = dir.GetFileSystemInfos("*", new EnumerationOptions
                {
                    AttributesToSkip = 0, // 숨김/시스템 파일도 포함
                    IgnoreInaccessible = false,
                    RecurseSubdirectories = false,
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!unreadable.ShouldRetry(dir.FullName, isDirectory: true, ex)) return;
            }
        }

        Array.Sort(children, (a, b) => string.CompareOrdinal(a.Name, b.Name));

        foreach (var child in children)
        {
            if (child is DirectoryInfo sub)
            {
                // 심볼릭 링크/정션은 따라가지 않는다(무한 루프·의도치 않은 대용량 방지).
                if (sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    skipped.Add(new SkippedItem(sub.FullName, L.T("심볼릭 링크/정션 폴더는 포함하지 않습니다.")));
                    continue;
                }
                string name = prefix + sub.Name + "/";
                plan.Add(new PlanItem(sub.FullName, name, true, 0, sub.LastWriteTimeUtc));
                AddDirectory(sub, name, archiveFull, unreadable, plan, ct);
            }
            else if (child is FileInfo file)
            {
                if (string.Equals(file.FullName, archiveFull, StringComparison.OrdinalIgnoreCase)) continue;
                plan.Add(new PlanItem(file.FullName, prefix + file.Name, false, file.Length, file.LastWriteTimeUtc));
            }
        }
    }

    #endregion

    #region 해제

    public static async Task<ExtractResult> ExtractAsync(
        string archivePath,
        string destinationDirectory,
        ExtractOptions? options = null,
        ConflictHandler? onConflict = null,
        IProgress<ArchiveProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new ExtractOptions();
        string archiveFull = Path.GetFullPath(archivePath);
        string destRoot = Path.GetFullPath(destinationDirectory);

        try
        {
            Directory.CreateDirectory(destRoot);
        }
        catch (DirectoryNotFoundException ex)
        {
            throw new ArchiveException(ArchiveErrorKind.DestinationNotFound, destRoot, ex);
        }
        catch (Exception ex)
        {
            throw ArchiveException.From(ex, destRoot);
        }

        var tracker = new ProgressTracker(progress, 0);
        var skipped = new List<SkippedItem>();
        var warnings = new List<string>();
        var directoryTimes = new List<(string Path, DateTime Utc)>();
        int files = 0, dirs = 0, longPaths = 0;
        long bytes = 0;
        ConflictAction? applyToAll = null;
        bool verifiedForOverwrite = false;
        string? current = null;
        string? partialFile = null;

        Stream data = OpenDecompressed(archiveFull, tracker, out var archiveKind);
        if (archiveKind == ArchiveKind.SingleFile)
            return await ExtractSingleFileAsync(data, archiveFull, destRoot, options, onConflict, tracker, cancellationToken)
                .ConfigureAwait(false);

        byte[] copyBuffer = System.Buffers.ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            await using var reader = new TarReader(data, leaveOpen: false);
            TarEntry? previous = null;
            while (true)
            {
                current = archiveFull;
                if (previous is not null) await DrainAsync(previous, cancellationToken).ConfigureAwait(false);
                var entry = await reader.GetNextEntryAsync(copyData: false, cancellationToken).ConfigureAwait(false);
                if (entry is null) break;
                previous = entry;

                tracker.CurrentItem = entry.Name;
                tracker.ItemsDone++;
                tracker.Report(force: false);

                if (options.EntryFilter is { } filter && !filter(entry.Name)) continue;

                var kind = MapKind(entry.EntryType);
                if (kind is ArchiveEntryKind.SymbolicLink or ArchiveEntryKind.HardLink)
                {
                    skipped.Add(new SkippedItem(entry.Name, L.T("링크 항목은 풀지 않습니다 (→ {0}).", entry.LinkName)));
                    continue;
                }
                if (kind == ArchiveEntryKind.Other)
                {
                    if (entry.EntryType is not (TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes))
                        skipped.Add(new SkippedItem(entry.Name, L.T("지원하지 않는 항목 형식입니다 ({0}).", entry.EntryType)));
                    continue;
                }

                var sanitize = EntryPathSanitizer.TrySanitize(entry.Name, out string relative);
                if (sanitize == EntryPathSanitizer.Result.Rejected)
                {
                    skipped.Add(new SkippedItem(entry.Name, L.T("안전하지 않은 경로(상위 폴더 탈출 등)라서 건너뜁니다.")));
                    continue;
                }

                string target = Path.GetFullPath(Path.Combine(destRoot, relative));
                if (!IsUnder(target, destRoot))
                {
                    skipped.Add(new SkippedItem(entry.Name, L.T("대상 폴더 밖을 가리키는 경로라서 건너뜁니다.")));
                    continue;
                }
                if (sanitize == EntryPathSanitizer.Result.Modified)
                    warnings.Add(L.T("이름 변경: {0} → {1}", entry.Name, Path.GetRelativePath(destRoot, target)));

                current = target;

                if (kind == ArchiveEntryKind.Directory)
                {
                    if (File.Exists(target))
                    {
                        skipped.Add(new SkippedItem(entry.Name, L.T("같은 이름의 파일이 있어 폴더를 만들 수 없습니다.")));
                        continue;
                    }
                    Directory.CreateDirectory(target);
                    directoryTimes.Add((target, entry.ModificationTime.UtcDateTime));
                    dirs++;
                    continue;
                }

                // ── 일반 파일 ──
                string? parent = Path.GetDirectoryName(target);
                if (parent is not null)
                {
                    if (File.Exists(parent))
                    {
                        skipped.Add(new SkippedItem(entry.Name, L.T("상위 경로에 같은 이름의 파일이 있어 풀 수 없습니다.")));
                        continue;
                    }
                    Directory.CreateDirectory(parent);
                }

                if (Directory.Exists(target))
                {
                    string renamed = ArchiveNaming.GetUniquePath(target);
                    warnings.Add(L.T("같은 이름의 폴더가 있어 이름 변경: {0} → {1}", entry.Name, Path.GetRelativePath(destRoot, renamed)));
                    target = renamed;
                }
                else if (File.Exists(target))
                {
                    var action = applyToAll ?? await ResolveConflictAsync(target, entry.Length, entry.ModificationTime, options, onConflict,
                        r => { if (r.ApplyToAll) applyToAll = r.Action; }, cancellationToken).ConfigureAwait(false);

                    switch (action)
                    {
                        case ConflictAction.Cancel:
                            throw new OperationCanceledException(cancellationToken);
                        case ConflictAction.Skip:
                            skipped.Add(new SkippedItem(target, L.T("이미 있는 파일이라 건너뛰었습니다.")));
                            continue;
                        case ConflictAction.Rename:
                            target = ArchiveNaming.GetUniquePath(target);
                            break;
                        case ConflictAction.Overwrite:
                            if (!verifiedForOverwrite)
                            {
                                current = archiveFull;
                                await VerifyBeforeOverwriteAsync(archiveFull, tracker, anyExtracted: files > 0, cancellationToken)
                                    .ConfigureAwait(false);
                                verifiedForOverwrite = true;
                            }
                            var attrs = File.GetAttributes(target);
                            if (attrs.HasFlag(FileAttributes.ReadOnly))
                                File.SetAttributes(target, attrs & ~FileAttributes.ReadOnly);
                            break;
                    }
                }

                current = target;
                if (target.Length >= 260) longPaths++;

                partialFile = target;
                WriteFile(entry.DataStream, target, copyBuffer, cancellationToken);
                partialFile = null;

                TrySetLastWriteTime(target, entry.ModificationTime.UtcDateTime, isDirectory: false);
                files++;
                bytes += entry.Length;
            }

            current = archiveFull;
            await VerifyToEndAsync(data, cancellationToken).ConfigureAwait(false);

            // 폴더 안에 파일을 쓰면 폴더 수정 시각이 바뀌므로 마지막에 한 번에 맞춘다(깊은 폴더부터).
            for (int i = directoryTimes.Count - 1; i >= 0; i--)
                TrySetLastWriteTime(directoryTimes[i].Path, directoryTimes[i].Utc, isDirectory: true);

            if (longPaths > 0)
                warnings.Add(L.T("경로가 260자를 넘는 파일이 {0}개 있습니다. 일부 프로그램(구형 탐색기 등)에서 열리지 않을 수 있습니다.", longPaths));

            tracker.Report(force: true);
            return new ExtractResult
            {
                DestinationDirectory = destRoot,
                FileCount = files,
                DirectoryCount = dirs,
                ExtractedBytes = bytes,
                Skipped = skipped,
                Warnings = warnings,
            };
        }
        catch (Exception ex)
        {
            if (partialFile is not null) TryDeleteFile(partialFile);
            if (ex is OperationCanceledException or ArchiveException) throw; // ArchiveException은 메시지가 이미 완성돼 있다.

            var mapped = ArchiveException.From(ex, current);
            if (mapped.Kind == ArchiveErrorKind.CorruptArchive)
            {
                // 이미 푼 파일은 남긴다(DECISIONS 4-3). 체크섬은 아카이브 전체에 하나라서 어느 파일이 깨졌는지는 알 수 없다.
                if (files > 0)
                    mapped = new ArchiveException(ArchiveErrorKind.CorruptArchive, archiveFull, ex,
                        L.T("압축 파일이 손상되었습니다.") + " " + L.T("이미 푼 파일은 지우지 않았지만, 일부가 원본과 다를 수 있습니다.")
                        + "\n" + L.T("경로: {0}", archiveFull) + "\n" + L.T("상세: {0}", ex.Message));
                else if (mapped.Path != archiveFull)
                    mapped = new ArchiveException(ArchiveErrorKind.CorruptArchive, archiveFull, ex);
            }
            throw mapped;
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(copyBuffer);
            await data.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 스트림의 남은 내용을 새 파일로 쓴다. 동기 입출력을 쓴다: 작업이 한 줄로 흘러가서 쓰는 동안 할 다른 일이 없고,
    /// 작은 파일 쓰기는 파일 캐시에 복사하고 바로 돌아오므로 비동기의 완료 통지·스레드 전환 비용이 더 크다
    /// (작은 파일 7,460개 기준 4.2초 → 3.7초). 그래서 이 메서드를 부르는 해제 작업은 UI 스레드에서 돌리면 안 된다.
    /// 취소는 버퍼 한 번 분량(1MB)마다 확인한다.
    /// </summary>
    /// <returns>쓴 바이트 수.</returns>
    private static long WriteFile(Stream? source, string target, byte[] buffer, CancellationToken ct)
    {
        using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, PerEntryFileBufferSize);
        if (source is null) return 0;

        long total = 0;
        int n;
        while ((n = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            output.Write(buffer, 0, n);
            total += n;
        }
        return total;
    }

    /// <summary>
    /// 일반 .zst(tar 아님)를 푼다. 결과는 파일 하나이고, 이름은 압축 파일 이름에서 만든다
    /// (<see cref="ArchiveNaming.GetSingleFileName"/>). 수정 시각은 zstd CLI처럼 압축 파일의 것을 따른다.
    /// </summary>
    private static async Task<ExtractResult> ExtractSingleFileAsync(Stream data, string archiveFull, string destRoot,
        ExtractOptions options, ConflictHandler? onConflict, ProgressTracker tracker, CancellationToken ct)
    {
        var skipped = new List<SkippedItem>();
        var warnings = new List<string>();
        string? partialFile = null;
        string? current = archiveFull;
        int files = 0;
        long bytes = 0;

        try
        {
            string name = ArchiveNaming.GetSingleFileName(archiveFull);
            tracker.CurrentItem = name;

            if (options.EntryFilter is not { } filter || filter(name))
            {
                if (EntryPathSanitizer.TrySanitize(name, out string relative) == EntryPathSanitizer.Result.Rejected)
                    relative = "extracted";
                string target = Path.GetFullPath(Path.Combine(destRoot, relative));
                DateTime modifiedUtc = File.GetLastWriteTimeUtc(archiveFull);
                bool skip = false;

                if (Directory.Exists(target))
                {
                    string renamed = ArchiveNaming.GetUniquePath(target);
                    warnings.Add(L.T("같은 이름의 폴더가 있어 이름 변경: {0} → {1}", name, Path.GetRelativePath(destRoot, renamed)));
                    target = renamed;
                }
                else if (File.Exists(target))
                {
                    var action = await ResolveConflictAsync(target, -1, modifiedUtc, options, onConflict, _ => { }, ct)
                        .ConfigureAwait(false);
                    switch (action)
                    {
                        case ConflictAction.Cancel:
                            throw new OperationCanceledException(ct);
                        case ConflictAction.Skip:
                            skipped.Add(new SkippedItem(target, L.T("이미 있는 파일이라 건너뛰었습니다.")));
                            skip = true;
                            break;
                        case ConflictAction.Rename:
                            target = ArchiveNaming.GetUniquePath(target);
                            break;
                        case ConflictAction.Overwrite:
                            current = archiveFull;
                            await VerifyBeforeOverwriteAsync(archiveFull, tracker, anyExtracted: false, ct).ConfigureAwait(false);
                            var attrs = File.GetAttributes(target);
                            if (attrs.HasFlag(FileAttributes.ReadOnly))
                                File.SetAttributes(target, attrs & ~FileAttributes.ReadOnly);
                            break;
                    }
                }

                if (!skip)
                {
                    current = target;
                    partialFile = target;
                    byte[] copyBuffer = System.Buffers.ArrayPool<byte>.Shared.Rent(CopyBufferSize);
                    try
                    {
                        bytes = WriteFile(data, target, copyBuffer, ct);
                    }
                    finally
                    {
                        System.Buffers.ArrayPool<byte>.Shared.Return(copyBuffer);
                    }
                    partialFile = null;
                    TrySetLastWriteTime(target, modifiedUtc, isDirectory: false);
                    files = 1;
                }
            }

            tracker.ItemsDone = 1;
            tracker.Report(force: true);
            return new ExtractResult
            {
                DestinationDirectory = destRoot,
                FileCount = files,
                ExtractedBytes = bytes,
                Skipped = skipped,
                Warnings = warnings,
            };
        }
        catch (Exception ex)
        {
            if (partialFile is not null) TryDeleteFile(partialFile);
            if (ex is OperationCanceledException) throw;

            var mapped = ArchiveException.From(ex, current);
            if (mapped.Kind == ArchiveErrorKind.CorruptArchive && mapped.Path != archiveFull)
                mapped = new ArchiveException(ArchiveErrorKind.CorruptArchive, archiveFull, ex);
            throw mapped;
        }
        finally
        {
            await data.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async ValueTask<ConflictAction> ResolveConflictAsync(string target, long incomingSize,
        DateTimeOffset incomingModified, ExtractOptions options,
        ConflictHandler? handler, Action<ConflictResolution> remember, CancellationToken ct)
    {
        if (handler is null) return options.DefaultConflictAction;

        var info = new FileInfo(target);
        var conflict = new FileConflict(target, info.Length, info.LastWriteTimeUtc, incomingSize, incomingModified);
        var resolution = await handler(conflict, ct).ConfigureAwait(false);
        remember(resolution);
        return resolution.Action;
    }

    #endregion

    #region 목록/검사

    /// <summary>
    /// 아카이브의 항목을 순서대로 돌려준다. tar에는 목차가 없으므로 전체를 끝까지 풀며 읽는다
    /// (디스크에는 아무것도 쓰지 않는다). 큰 아카이브는 시간이 걸린다.
    /// </summary>
    public static async IAsyncEnumerable<ArchiveEntryInfo> ListAsync(
        string archivePath,
        IProgress<ArchiveProgress>? progress = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        string archiveFull = Path.GetFullPath(archivePath);
        var tracker = new ProgressTracker(progress, 0);
        Stream data = OpenDecompressed(archiveFull, tracker, out var archiveKind);

        if (archiveKind == ArchiveKind.SingleFile)
        {
            // 일반 .zst: 항목은 하나뿐이다. 크기는 끝까지 풀어 봐야 알 수 있다(디스크에는 쓰지 않는다).
            long size;
            await using (data.ConfigureAwait(false))
            {
                try
                {
                    size = await CountBytesAsync(data, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var mapped = ArchiveException.From(ex, archiveFull);
                    throw mapped.Kind == ArchiveErrorKind.Unknown
                        ? new ArchiveException(ArchiveErrorKind.CorruptArchive, archiveFull, ex)
                        : mapped;
                }
            }
            tracker.ItemsDone = 1;
            tracker.Report(force: true);
            yield return new ArchiveEntryInfo(ArchiveNaming.GetSingleFileName(archiveFull), ArchiveEntryKind.File, size,
                File.GetLastWriteTimeUtc(archiveFull), null);
            yield break;
        }

        await using var reader = new TarReader(data, leaveOpen: false);
        TarEntry? previous = null;

        while (true)
        {
            TarEntry? entry;
            try
            {
                if (previous is not null) await DrainAsync(previous, cancellationToken).ConfigureAwait(false);
                entry = await reader.GetNextEntryAsync(copyData: false, cancellationToken).ConfigureAwait(false);
                previous = entry;
                if (entry is null) await VerifyToEndAsync(data, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not ArchiveException)
            {
                throw new ArchiveException(ArchiveException.Classify(ex) == ArchiveErrorKind.Unknown
                    ? ArchiveErrorKind.CorruptArchive
                    : ArchiveException.Classify(ex), archiveFull, ex);
            }
            if (entry is null) break;

            var kind = MapKind(entry.EntryType);
            if (entry.EntryType is TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes) continue;

            tracker.ItemsDone++;
            tracker.CurrentItem = entry.Name;
            tracker.Report(force: false);

            yield return new ArchiveEntryInfo(entry.Name, kind, entry.Length, entry.ModificationTime,
                string.IsNullOrEmpty(entry.LinkName) ? null : entry.LinkName);
        }
        tracker.Report(force: true);
    }

    /// <summary>
    /// tar 묶음(.tar.zst)인지 파일 하나만 압축한 일반 .zst인지 알아낸다. 앞부분 512바이트만 풀어 본다.
    /// </summary>
    public static ArchiveKind DetectKind(string archivePath)
    {
        string archiveFull = Path.GetFullPath(archivePath);
        using var data = OpenDecompressed(archiveFull, new ProgressTracker(null, 0), out var kind);
        return kind;
    }

    #endregion

    #region 공통

    private const int TarBlockSize = 512;

    /// <summary>
    /// 입력 파일 → zstd 해제 스트림을 연다. 반환된 스트림을 Dispose하면 전부 닫힌다.
    /// 앞의 한 블록을 미리 읽어 tar인지 판별하고, 읽은 부분은 스트림 앞에 다시 붙여 돌려준다.
    /// </summary>
    private static Stream OpenDecompressed(string archiveFull, ProgressTracker tracker, out ArchiveKind kind)
    {
        FileStream fs;
        try
        {
            fs = new FileStream(archiveFull, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, FileBufferSize);
        }
        catch (Exception ex)
        {
            throw ArchiveException.From(ex, archiveFull);
        }

        try
        {
            tracker.Total = fs.Length;
            var counting = new CountingReadStream(fs, tracker.Add, leaveOpen: false);
            var zstd = new DecompressionStream(counting, checkEndOfStream: true, leaveOpen: false);

            byte[] head = new byte[TarBlockSize];
            int read = 0;
            while (read < head.Length)
            {
                int n = zstd.Read(head, read, head.Length - read);
                if (n == 0) break;
                read += n;
            }
            kind = LooksLikeTar(head.AsSpan(0, read)) ? ArchiveKind.Tar : ArchiveKind.SingleFile;
            return new PrefixStream(head.AsMemory(0, read), zstd);
        }
        catch (Exception ex)
        {
            fs.Dispose();
            throw ArchiveException.From(ex, archiveFull);
        }
    }

    /// <summary>
    /// 첫 블록이 tar 헤더인지 본다. tar 헤더는 512바이트이고 148~155 위치에 헤더 전체의 체크섬(8진수)이 있다.
    /// 체크섬은 모든 tar 형식(V7, ustar, PAX, GNU)에 공통이라 "ustar" 표식보다 넓게 맞는다.
    /// 전부 0인 블록은 빈 tar(끝 표시)로 본다.
    /// </summary>
    internal static bool LooksLikeTar(ReadOnlySpan<byte> block)
    {
        if (block.Length < TarBlockSize) return false;
        block = block[..TarBlockSize];
        if (block.IndexOfAnyExcept((byte)0) < 0) return true;

        // 체크섬 칸 자체는 공백 8개로 치고 더한다.
        long sum = 0;
        for (int i = 0; i < TarBlockSize; i++)
            sum += i is >= 148 and < 156 ? (byte)' ' : block[i];

        long stored = 0;
        bool anyDigit = false;
        foreach (byte b in block.Slice(148, 8))
        {
            if (b is (byte)' ' or 0)
            {
                if (anyDigit) break;
                continue;
            }
            if (b is < (byte)'0' or > (byte)'7') return false;
            stored = stored * 8 + (b - '0');
            anyDigit = true;
        }
        return anyDigit && stored == sum;
    }

    private static async ValueTask<long> CountBytesAsync(Stream s, CancellationToken ct)
    {
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            long total = 0;
            int n;
            while ((n = await s.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0) total += n;
            return total;
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// tar가 끝난 뒤에 남은 압축 스트림을 끝까지 읽어 버린다. 이 처리를 지우지 말 것.
    /// zstd 체크섬은 프레임 맨 끝에 있고, 해독기는 프레임의 마지막 바이트까지 내보낸 뒤에야 비교한다.
    /// TarReader는 끝 표시(0으로 찬 블록)를 만나면 더 읽지 않으므로, 여기서 마저 읽지 않으면
    /// 체크섬 불일치도, 끝부분이 잘린 것(checkEndOfStream)도 알아채지 못한다
    /// (회귀 테스트: TarZstArchiveTests.Damaged_content_is_detected_by_checksum).
    /// </summary>
    private static async ValueTask VerifyToEndAsync(Stream data, CancellationToken ct) =>
        await CountBytesAsync(data, ct).ConfigureAwait(false);

    /// <summary>
    /// 기존 파일을 덮어쓰기 전에 아카이브 전체를 따로 열어 끝까지 풀어 본다(디스크에는 쓰지 않는다).
    /// 체크섬은 맨 끝에 있어서, 풀면서 확인하면 손상을 알았을 때는 멀쩡하던 기존 파일이 이미 바뀐 뒤다.
    /// 작업마다 첫 덮어쓰기 직전에 한 번만 부른다. 덮어쓸 일이 없으면 부르지 않으므로 비용도 없다.
    /// 진행률은 전체 양에 아카이브 크기를 한 번 더 얹어 이어서 센다(막대가 한 번 줄었다가 계속 나아간다).
    /// </summary>
    private static async ValueTask VerifyBeforeOverwriteAsync(string archiveFull, ProgressTracker tracker,
        bool anyExtracted, CancellationToken ct)
    {
        string? item = tracker.CurrentItem;
        tracker.CurrentItem = L.T("덮어쓰기 전에 압축 파일을 검사하는 중...");
        try
        {
            var fs = new FileStream(archiveFull, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, FileBufferSize);
            var zstd = new DecompressionStream(new CountingReadStream(fs, tracker.Add, leaveOpen: false),
                checkEndOfStream: true, leaveOpen: false);
            await using (zstd.ConfigureAwait(false))
            {
                tracker.Total += fs.Length;
                tracker.Report(force: true);
                await CountBytesAsync(zstd, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var mapped = ArchiveException.From(ex, archiveFull);
            if (mapped.Kind != ArchiveErrorKind.CorruptArchive) throw mapped;

            string text = L.T("압축 파일이 손상되어 기존 파일을 덮어쓰지 않았습니다.");
            if (anyExtracted) text += " " + L.T("이미 푼 파일은 지우지 않았지만, 일부가 원본과 다를 수 있습니다.");
            throw new ArchiveException(ArchiveErrorKind.CorruptArchive, archiveFull, ex,
                text + "\n" + L.T("경로: {0}", archiveFull) + "\n" + L.T("상세: {0}", ex.Message));
        }
        tracker.CurrentItem = item;
    }

    /// <summary>
    /// 읽지 않은 엔트리 데이터를 직접 끝까지 읽어 버린다.
    /// .NET 9의 TarReader는 탐색 불가능한 스트림에서 1바이트짜리 엔트리 데이터를 스스로 건너뛸 때
    /// 다음 헤더 위치를 잘못 계산하는 버그가 있다(재현: TarZstArchiveTests.Skipping_tiny_entries_works).
    /// .NET 10에서 고쳐졌는지 확인되면 제거를 검토한다.
    /// 탐색 불가능한 스트림은 어차피 읽어서 버리는 수밖에 없으므로 비용 차이는 없다.
    /// </summary>
    private static async ValueTask DrainAsync(TarEntry entry, CancellationToken ct)
    {
        if (entry.DataStream is not { } s) return;
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            while (await s.ReadAsync(buffer, ct).ConfigureAwait(false) > 0) { }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static ArchiveEntryKind MapKind(TarEntryType type) => type switch
    {
        TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile => ArchiveEntryKind.File,
        TarEntryType.Directory => ArchiveEntryKind.Directory,
        TarEntryType.SymbolicLink => ArchiveEntryKind.SymbolicLink,
        TarEntryType.HardLink => ArchiveEntryKind.HardLink,
        _ => ArchiveEntryKind.Other,
    };

    private static bool IsUnder(string path, string root)
    {
        string r = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return path.StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    private static void TrySetLastWriteTime(string path, DateTime utc, bool isDirectory)
    {
        if (utc == default || utc.Year < 1601) return; // Windows 파일 시각의 하한
        try
        {
            if (isDirectory) Directory.SetLastWriteTimeUtc(path, utc);
            else File.SetLastWriteTimeUtc(path, utc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            // 시각 설정 실패는 치명적이지 않다.
        }
    }

    private static void SafeDispose(IDisposable? d)
    {
        try { d?.Dispose(); } catch { /* 정리 중 오류는 무시 */ }
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); } catch { /* 지우지 못해도 원래 오류를 우선한다 */ }
    }

    #endregion
}
