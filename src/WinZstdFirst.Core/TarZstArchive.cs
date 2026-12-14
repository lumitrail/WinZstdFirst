using System.Formats.Tar;
using System.Runtime.CompilerServices;
using WinZstdFirst.Core.Crypto;
using WinZstdFirst.Core.IO;
using ZstdSharp;
using ZstdSharp.Unsafe;

namespace WinZstdFirst.Core;

/// <summary>
/// tar.zst 압축/해제/목록 진입점.
/// 모든 작업은 스트림 파이프라인으로 처리하며 중간 .tar 파일을 디스크에 만들지 않는다.
///   압축: 원본 파일 → TarWriter → zstd → (암호화) → 출력 파일
///   해제: 입력 파일 → (복호화) → zstd → TarReader → 대상 파일
/// </summary>
public static class TarZstArchive
{
    private const int FileBufferSize = 1 << 20;

    #region 압축

    private sealed record PlanItem(string FullPath, string EntryName, bool IsDirectory, long Length, DateTime LastWriteUtc);

    public static async Task<CompressResult> CompressAsync(
        IReadOnlyList<string> sources,
        string archivePath,
        CompressOptions? options = null,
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
        var plan = await Task.Run(() => BuildPlan(sources, archiveFull, options, skipped, cancellationToken), cancellationToken)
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

        EncryptingStream? encrypt = null;
        CompressionStream? zstd = null;
        TarWriter? tar = null;
        int files = 0, dirs = 0;
        string? current = null;
        try
        {
            Stream target = output;
            if (!string.IsNullOrEmpty(options.Password))
                target = encrypt = new EncryptingStream(output, options.Password, leaveOpen: true);

            zstd = new CompressionStream(target, options.Level, leaveOpen: true);
            zstd.SetParameter(ZSTD_cParameter.ZSTD_c_checksumFlag, 1);
            ConfigureThreads(zstd, options.Threads);

            tar = new TarWriter(zstd, TarEntryFormat.Pax, leaveOpen: true);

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
                    FileStream source;
                    try
                    {
                        source = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read,
                            FileShare.Read | FileShare.Delete, FileBufferSize, FileOptions.SequentialScan);
                    }
                    catch (Exception ex) when (options.ContinueOnUnreadableFile && ex is IOException or UnauthorizedAccessException)
                    {
                        skipped.Add(new SkippedItem(item.FullPath, ArchiveException.From(ex).Message));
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
            await zstd.DisposeAsync().ConfigureAwait(false);
            zstd = null;
            encrypt?.Dispose();
            encrypt = null;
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
            SafeDispose(tar);
            SafeDispose(zstd);
            SafeDispose(encrypt);
            SafeDispose(output);
            TryDeleteFile(archiveFull);

            if (ex is OperationCanceledException) throw;
            throw ArchiveException.From(ex, current);
        }
    }

    private static void ConfigureThreads(CompressionStream zstd, int? threads)
    {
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

    private static List<PlanItem> BuildPlan(IReadOnlyList<string> sources, string archiveFull, CompressOptions options,
        List<SkippedItem> skipped, CancellationToken ct)
    {
        var plan = new List<PlanItem>();
        foreach (var src in sources)
        {
            string full = Path.GetFullPath(src);
            if (full.Length > 3) full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (string.Equals(full, archiveFull, StringComparison.OrdinalIgnoreCase))
                throw new ArchiveException(ArchiveErrorKind.DestinationExists, full,
                    message: $"압축 대상과 출력 파일이 같습니다.\n경로: {full}");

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
                AddDirectory(di, name + "/", archiveFull, options, plan, skipped, ct);
            }
            else
            {
                throw new ArchiveException(ArchiveErrorKind.SourceNotFound, full);
            }
        }
        return plan;
    }

    private static void AddDirectory(DirectoryInfo dir, string prefix, string archiveFull, CompressOptions options,
        List<PlanItem> plan, List<SkippedItem> skipped, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        FileSystemInfo[] children;
        try
        {
            children = dir.GetFileSystemInfos("*", new EnumerationOptions
            {
                AttributesToSkip = 0, // 숨김/시스템 파일도 포함
                IgnoreInaccessible = false,
                RecurseSubdirectories = false,
            });
        }
        catch (Exception ex) when (options.ContinueOnUnreadableFile && ex is IOException or UnauthorizedAccessException)
        {
            skipped.Add(new SkippedItem(dir.FullName, ArchiveException.From(ex).Message));
            return;
        }

        Array.Sort(children, (a, b) => string.CompareOrdinal(a.Name, b.Name));

        foreach (var child in children)
        {
            if (child is DirectoryInfo sub)
            {
                // 심볼릭 링크/정션은 따라가지 않는다(무한 루프·의도치 않은 대용량 방지).
                if (sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    skipped.Add(new SkippedItem(sub.FullName, "심볼릭 링크/정션 폴더는 포함하지 않습니다."));
                    continue;
                }
                string name = prefix + sub.Name + "/";
                plan.Add(new PlanItem(sub.FullName, name, true, 0, sub.LastWriteTimeUtc));
                AddDirectory(sub, name, archiveFull, options, plan, skipped, ct);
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
        string? current = null;
        string? partialFile = null;

        Stream data = OpenDecompressed(archiveFull, options.Password, tracker);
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
                    skipped.Add(new SkippedItem(entry.Name, $"링크 항목은 풀지 않습니다 (→ {entry.LinkName})."));
                    continue;
                }
                if (kind == ArchiveEntryKind.Other)
                {
                    if (entry.EntryType is not (TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes))
                        skipped.Add(new SkippedItem(entry.Name, $"지원하지 않는 항목 형식입니다 ({entry.EntryType})."));
                    continue;
                }

                var sanitize = EntryPathSanitizer.TrySanitize(entry.Name, out string relative);
                if (sanitize == EntryPathSanitizer.Result.Rejected)
                {
                    skipped.Add(new SkippedItem(entry.Name, "안전하지 않은 경로(상위 폴더 탈출 등)라서 건너뜁니다."));
                    continue;
                }

                string target = Path.GetFullPath(Path.Combine(destRoot, relative));
                if (!IsUnder(target, destRoot))
                {
                    skipped.Add(new SkippedItem(entry.Name, "대상 폴더 밖을 가리키는 경로라서 건너뜁니다."));
                    continue;
                }
                if (sanitize == EntryPathSanitizer.Result.Modified)
                    warnings.Add($"이름 변경: {entry.Name} → {Path.GetRelativePath(destRoot, target)}");

                current = target;

                if (kind == ArchiveEntryKind.Directory)
                {
                    if (File.Exists(target))
                    {
                        skipped.Add(new SkippedItem(entry.Name, "같은 이름의 파일이 있어 폴더를 만들 수 없습니다."));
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
                        skipped.Add(new SkippedItem(entry.Name, "상위 경로에 같은 이름의 파일이 있어 풀 수 없습니다."));
                        continue;
                    }
                    Directory.CreateDirectory(parent);
                }

                if (Directory.Exists(target))
                {
                    string renamed = ArchiveNaming.GetUniquePath(target);
                    warnings.Add($"같은 이름의 폴더가 있어 이름 변경: {entry.Name} → {Path.GetRelativePath(destRoot, renamed)}");
                    target = renamed;
                }
                else if (File.Exists(target))
                {
                    var action = applyToAll ?? await ResolveConflictAsync(target, entry, options, onConflict,
                        r => { if (r.ApplyToAll) applyToAll = r.Action; }, cancellationToken).ConfigureAwait(false);

                    switch (action)
                    {
                        case ConflictAction.Cancel:
                            throw new OperationCanceledException(cancellationToken);
                        case ConflictAction.Skip:
                            skipped.Add(new SkippedItem(target, "이미 있는 파일이라 건너뛰었습니다."));
                            continue;
                        case ConflictAction.Rename:
                            target = ArchiveNaming.GetUniquePath(target);
                            break;
                        case ConflictAction.Overwrite:
                            var attrs = File.GetAttributes(target);
                            if (attrs.HasFlag(FileAttributes.ReadOnly))
                                File.SetAttributes(target, attrs & ~FileAttributes.ReadOnly);
                            break;
                    }
                }

                current = target;
                if (target.Length >= 260) longPaths++;

                partialFile = target;
                await using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None,
                                 FileBufferSize, FileOptions.Asynchronous))
                {
                    if (entry.DataStream is { } stream)
                        await stream.CopyToAsync(output, FileBufferSize, cancellationToken).ConfigureAwait(false);
                }
                partialFile = null;

                TrySetLastWriteTime(target, entry.ModificationTime.UtcDateTime, isDirectory: false);
                files++;
                bytes += entry.Length;
            }

            // 폴더 안에 파일을 쓰면 폴더 수정 시각이 바뀌므로 마지막에 한 번에 맞춘다(깊은 폴더부터).
            for (int i = directoryTimes.Count - 1; i >= 0; i--)
                TrySetLastWriteTime(directoryTimes[i].Path, directoryTimes[i].Utc, isDirectory: true);

            if (longPaths > 0)
                warnings.Add($"경로가 260자를 넘는 파일이 {longPaths}개 있습니다. 일부 프로그램(구형 탐색기 등)에서 열리지 않을 수 있습니다.");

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

    private static async ValueTask<ConflictAction> ResolveConflictAsync(string target, TarEntry entry, ExtractOptions options,
        ConflictHandler? handler, Action<ConflictResolution> remember, CancellationToken ct)
    {
        if (handler is null) return options.DefaultConflictAction;

        var info = new FileInfo(target);
        var conflict = new FileConflict(target, info.Length, info.LastWriteTimeUtc, entry.Length, entry.ModificationTime);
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
        string? password = null,
        IProgress<ArchiveProgress>? progress = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        string archiveFull = Path.GetFullPath(archivePath);
        var tracker = new ProgressTracker(progress, 0);
        Stream data = OpenDecompressed(archiveFull, password, tracker);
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

    public static bool IsEncrypted(string archivePath)
    {
        try
        {
            return EncryptionFormat.IsEncrypted(archivePath);
        }
        catch (Exception ex)
        {
            throw ArchiveException.From(ex, archivePath);
        }
    }

    /// <summary>첫 암호화 레코드만 복호화해 암호가 맞는지 확인한다(아카이브 전체를 읽지 않음).</summary>
    public static bool VerifyPassword(string archivePath, string password)
    {
        try
        {
            using var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var _ = new DecryptingStream(fs, password, leaveOpen: true);
            return true;
        }
        catch (ArchiveException ex) when (ex.Kind == ArchiveErrorKind.InvalidPassword)
        {
            return false;
        }
        catch (Exception ex) when (ex is not ArchiveException)
        {
            throw ArchiveException.From(ex, archivePath);
        }
    }

    #endregion

    #region 공통

    /// <summary>입력 파일 → (복호화) → zstd 해제 스트림을 연다. 반환된 스트림을 Dispose하면 전부 닫힌다.</summary>
    private static Stream OpenDecompressed(string archiveFull, string? password, ProgressTracker tracker)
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
            bool encrypted = EncryptionFormat.IsEncrypted(fs);
            Stream s = new CountingReadStream(fs, tracker.Add, leaveOpen: false);
            if (encrypted)
            {
                if (string.IsNullOrEmpty(password))
                    throw new ArchiveException(ArchiveErrorKind.PasswordRequired, archiveFull);
                s = new DecryptingStream(s, password, leaveOpen: false);
            }
            return new DecompressionStream(s, checkEndOfStream: true, leaveOpen: false);
        }
        catch (Exception ex)
        {
            fs.Dispose();
            if (ex is ArchiveException ae) throw ae.Path is null ? new ArchiveException(ae.Kind, archiveFull, ae, ae.Message) : ae;
            throw ArchiveException.From(ex, archiveFull);
        }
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
