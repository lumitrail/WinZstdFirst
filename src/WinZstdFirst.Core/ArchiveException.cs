using System.Security.Cryptography;
using ZstdSharp;

namespace WinZstdFirst.Core;

/// <summary>사용자에게 보여줄 수 있는 아카이브 작업 오류의 분류.</summary>
public enum ArchiveErrorKind
{
    Unknown,
    SourceNotFound,
    DestinationNotFound,
    DestinationExists,
    AccessDenied,
    FileInUse,
    DiskFull,
    PathTooLong,
    CorruptArchive,
    PasswordRequired,
    InvalidPassword,
    IoError,
}

/// <summary>
/// 코어 라이브러리가 밖으로 던지는 유일한 오류 타입(취소는 <see cref="OperationCanceledException"/>).
/// UI는 <see cref="Kind"/>로 분기하고 <see cref="Exception.Message"/>를 그대로 보여주면 된다.
/// </summary>
public sealed class ArchiveException : Exception
{
    public ArchiveErrorKind Kind { get; }

    /// <summary>문제가 된 파일/폴더 경로(알 수 있을 때).</summary>
    public string? Path { get; }

    public ArchiveException(ArchiveErrorKind kind, string? path = null, Exception? inner = null, string? message = null)
        : base(message ?? BuildMessage(kind, path, inner), inner)
    {
        Kind = kind;
        Path = path;
    }

    /// <summary>임의의 예외를 <see cref="ArchiveException"/>으로 변환한다. 취소 예외는 호출 측에서 걸러야 한다.</summary>
    public static ArchiveException From(Exception ex, string? path = null)
    {
        if (ex is ArchiveException ae) return ae;
        var kind = Classify(ex);
        return new ArchiveException(kind, path, ex);
    }

    internal static ArchiveErrorKind Classify(Exception ex) => ex switch
    {
        ArchiveException ae => ae.Kind,
        FileNotFoundException or DirectoryNotFoundException => ArchiveErrorKind.SourceNotFound,
        UnauthorizedAccessException => ArchiveErrorKind.AccessDenied,
        PathTooLongException => ArchiveErrorKind.PathTooLong,
        InvalidDataException or FormatException or EndOfStreamException or ZstdException => ArchiveErrorKind.CorruptArchive,
        AuthenticationTagMismatchException => ArchiveErrorKind.CorruptArchive,
        IOException io => ClassifyIo(io),
        _ => ArchiveErrorKind.Unknown,
    };

    private static ArchiveErrorKind ClassifyIo(IOException io)
    {
        // HRESULT 하위 16비트가 Win32 오류 코드다.
        return (io.HResult & 0xFFFF) switch
        {
            0x20 or 0x21 => ArchiveErrorKind.FileInUse,      // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION
            0x27 or 0x70 => ArchiveErrorKind.DiskFull,       // ERROR_HANDLE_DISK_FULL, ERROR_DISK_FULL
            0x05 => ArchiveErrorKind.AccessDenied,           // ERROR_ACCESS_DENIED
            0x50 or 0xB7 => ArchiveErrorKind.DestinationExists, // ERROR_FILE_EXISTS, ERROR_ALREADY_EXISTS
            0xCE => ArchiveErrorKind.PathTooLong,            // ERROR_FILENAME_EXCED_RANGE
            _ => ArchiveErrorKind.IoError,
        };
    }

    private static string BuildMessage(ArchiveErrorKind kind, string? path, Exception? inner)
    {
        string where = path is null ? "" : $"\n경로: {path}";
        string detail = inner is null ? "" : $"\n상세: {inner.Message}";
        string text = kind switch
        {
            ArchiveErrorKind.SourceNotFound => "원본 파일 또는 폴더를 찾을 수 없습니다.",
            ArchiveErrorKind.DestinationNotFound => "대상 위치를 찾을 수 없습니다.",
            ArchiveErrorKind.DestinationExists => "같은 이름의 파일이 이미 있습니다.",
            ArchiveErrorKind.AccessDenied => "접근이 거부되었습니다. 권한을 확인하세요.",
            ArchiveErrorKind.FileInUse => "다른 프로그램이 파일을 사용 중입니다.",
            ArchiveErrorKind.DiskFull => "디스크 공간이 부족합니다.",
            ArchiveErrorKind.PathTooLong => "경로가 너무 깁니다.",
            ArchiveErrorKind.CorruptArchive => "압축 파일이 손상되었거나 tar.zst 형식이 아닙니다.",
            ArchiveErrorKind.PasswordRequired => "암호가 필요한 압축 파일입니다.",
            ArchiveErrorKind.InvalidPassword => "암호가 올바르지 않습니다.",
            ArchiveErrorKind.IoError => "입출력 오류가 발생했습니다.",
            _ => "알 수 없는 오류가 발생했습니다.",
        };
        return text + where + detail;
    }
}
