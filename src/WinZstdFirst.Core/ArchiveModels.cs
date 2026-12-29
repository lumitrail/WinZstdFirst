namespace WinZstdFirst.Core;

public sealed class CompressOptions
{
    public const int MinLevel = 1;
    public const int MaxLevel = 22;
    public const int DefaultLevel = 3;

    /// <summary>zstd 압축 레벨(1~22). 19 이상은 매우 느리다.</summary>
    public int Level { get; init; } = DefaultLevel;

    /// <summary>zstd 작업 스레드 수. 0이면 단일 스레드, null이면 논리 코어 수를 쓴다.</summary>
    public int? Threads { get; init; }

    /// <summary>
    /// 원본 파일을 읽을 수 없을 때(잠김/권한/삭제) 건너뛰고 계속할지. false면 즉시 실패.
    /// <see cref="UnreadableHandler"/>를 넘기면 이 값 대신 처리기의 답을 따른다.
    /// </summary>
    public bool ContinueOnUnreadableFile { get; init; } = true;

    /// <summary>대상 파일이 이미 있으면 덮어쓸지. false면 <see cref="ArchiveErrorKind.DestinationExists"/>.</summary>
    public bool Overwrite { get; init; }
}

public enum UnreadableAction
{
    Skip,
    Retry,
    Cancel,
}

/// <param name="ApplyToAll">건너뛰기에만 의미가 있다: 이후 읽을 수 없는 항목도 묻지 않고 건너뛴다.</param>
public readonly record struct UnreadableResolution(UnreadableAction Action, bool ApplyToAll = false);

/// <summary>압축 중 읽을 수 없는 원본 파일/폴더의 정보.</summary>
public sealed record UnreadableItem(string Path, bool IsDirectory, string Reason);

/// <summary>읽을 수 없는 원본을 만나면 호출된다. 작업 스레드에서 호출되므로 UI 스레드 전환은 구현 측 책임이다.</summary>
public delegate ValueTask<UnreadableResolution> UnreadableHandler(UnreadableItem item, CancellationToken cancellationToken);

public sealed class ExtractOptions
{
    /// <summary>tar 엔트리 이름(원본 그대로)을 받아 풀지 여부를 돌려준다. null이면 전부 푼다.</summary>
    public Func<string, bool>? EntryFilter { get; init; }

    /// <summary>충돌 처리기가 없을 때 쓸 기본 동작.</summary>
    public ConflictAction DefaultConflictAction { get; init; } = ConflictAction.Rename;
}

public enum ConflictAction
{
    Overwrite,
    Skip,
    Rename,
    Cancel,
}

public readonly record struct ConflictResolution(ConflictAction Action, bool ApplyToAll = false);

/// <summary>zstd 파일 안에 들어 있는 것의 종류.</summary>
public enum ArchiveKind
{
    /// <summary>tar 묶음을 zstd로 압축한 것(.tar.zst).</summary>
    Tar,

    /// <summary>tar 없이 파일 하나만 zstd로 압축한 것(일반 .zst). 안에 파일 이름·목록이 없다.</summary>
    SingleFile,
}

/// <summary>압축 해제 중 대상 경로에 파일이 이미 있을 때의 정보.</summary>
/// <param name="IncomingSize">압축 파일 안의 크기. 일반 .zst는 풀기 전에 알 수 없어서 -1이다.</param>
public sealed record FileConflict(
    string TargetPath,
    long ExistingSize,
    DateTime ExistingModifiedUtc,
    long IncomingSize,
    DateTimeOffset IncomingModified);

/// <summary>충돌이 생길 때 호출된다. 작업 스레드에서 호출되므로 UI 스레드 전환은 구현 측 책임이다.</summary>
public delegate ValueTask<ConflictResolution> ConflictHandler(FileConflict conflict, CancellationToken cancellationToken);

public sealed record ArchiveProgress(long ProcessedBytes, long TotalBytes, string? CurrentItem, int ItemsDone)
{
    public double Fraction => TotalBytes <= 0 ? 0 : Math.Clamp((double)ProcessedBytes / TotalBytes, 0, 1);
}

public sealed record SkippedItem(string Path, string Reason);

public sealed class CompressResult
{
    public required string ArchivePath { get; init; }
    public int FileCount { get; init; }
    public int DirectoryCount { get; init; }
    public long UncompressedBytes { get; init; }
    public long ArchiveBytes { get; init; }
    public IReadOnlyList<SkippedItem> Skipped { get; init; } = [];
}

public sealed class ExtractResult
{
    public required string DestinationDirectory { get; init; }
    public int FileCount { get; init; }
    public int DirectoryCount { get; init; }
    public long ExtractedBytes { get; init; }
    public IReadOnlyList<SkippedItem> Skipped { get; init; } = [];

    /// <summary>Windows에서 위험하거나 쓸 수 없는 이름이라 바꿔서 푼 항목 (원래 이름 → 실제 경로).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public enum ArchiveEntryKind
{
    File,
    Directory,
    SymbolicLink,
    HardLink,
    Other,
}

public sealed record ArchiveEntryInfo(
    string Name,
    ArchiveEntryKind Kind,
    long Size,
    DateTimeOffset Modified,
    string? LinkTarget);
