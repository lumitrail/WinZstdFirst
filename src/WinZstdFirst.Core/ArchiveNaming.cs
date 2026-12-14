namespace WinZstdFirst.Core;

/// <summary>아카이브 파일명/출력 경로 규칙.</summary>
public static class ArchiveNaming
{
    public const string Extension = ".tar.zst";

    /// <summary>암호화된 아카이브 확장자. 다른 zstd 도구가 평문 zstd로 오인하지 않도록 따로 둔다.</summary>
    public const string EncryptedExtension = ".tar.zst.wze";

    // 긴 것부터 검사해야 ".tar.zst.wze"가 ".wze"보다 먼저 잡힌다.
    private static readonly string[] KnownExtensions =
    [
        ".tar.zst.wze",
        ".tzst.wze",
        ".tar.zst",
        ".tar.zstd",
        ".tzst",
        ".wze",
        ".zst",
    ];

    public static bool IsArchivePath(string path) => GetArchiveExtension(path) is not null;

    /// <summary>알려진 아카이브 확장자(복합 확장자 포함)를 돌려준다. 없으면 null.</summary>
    public static string? GetArchiveExtension(string path)
    {
        string name = Path.GetFileName(path);
        foreach (var ext in KnownExtensions)
        {
            if (name.Length > ext.Length && name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return name[^ext.Length..];
        }
        return null;
    }

    /// <summary>"data.tar.zst" → "data". 아카이브 확장자가 없으면 일반 확장자만 뗀다.</summary>
    public static string GetArchiveBaseName(string archivePath)
    {
        string name = Path.GetFileName(archivePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string? ext = GetArchiveExtension(name);
        return ext is null ? Path.GetFileNameWithoutExtension(name) : name[..^ext.Length];
    }

    /// <summary>빠른 압축 해제 대상 폴더: "dir/data.tar.zst" → "dir/data".</summary>
    public static string GetQuickExtractDirectory(string archivePath)
    {
        string full = Path.GetFullPath(archivePath);
        string parent = Path.GetDirectoryName(full) ?? throw new ArchiveException(ArchiveErrorKind.DestinationNotFound, full);
        string baseName = GetArchiveBaseName(full);
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "extracted";
        return Path.Combine(parent, baseName);
    }

    /// <summary>
    /// 빠른 압축 시 출력 경로.
    /// 대상 1개면 그 파일(확장자 제외)/폴더 이름, 여러 개면 상위 폴더 이름. 출력 위치는 원본이 있는 폴더.
    /// </summary>
    public static string GetQuickArchivePath(IReadOnlyList<string> sources, bool encrypted)
    {
        if (sources.Count == 0) throw new ArgumentException("압축 대상이 없습니다.", nameof(sources));

        string first = Path.GetFullPath(sources[0]).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string parent = Path.GetDirectoryName(first) ?? first; // 드라이브 루트 자체를 고른 경우

        string baseName;
        if (sources.Count == 1)
        {
            baseName = Directory.Exists(first)
                ? Path.GetFileName(first)
                : Path.GetFileNameWithoutExtension(first);
            // ".gitignore"처럼 확장자만 있는 이름은 전체 이름을 쓴다.
            if (string.IsNullOrWhiteSpace(baseName)) baseName = Path.GetFileName(first);
        }
        else
        {
            baseName = Path.GetFileName(parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }

        if (string.IsNullOrWhiteSpace(baseName))
        {
            // "C:\" 같은 루트: 드라이브 문자를 이름으로 쓴다.
            string root = Path.GetPathRoot(first) ?? "";
            baseName = root.TrimEnd(':', '\\', '/') is { Length: > 0 } drive ? drive : "archive";
        }

        return Path.Combine(parent, baseName + (encrypted ? EncryptedExtension : Extension));
    }

    /// <summary>이미 존재하면 "name (2).tar.zst", "name (3).tar.zst" ... 처럼 비어 있는 경로를 찾는다.</summary>
    public static string GetUniquePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;

        string dir = Path.GetDirectoryName(path) ?? "";
        string name = Path.GetFileName(path);
        string ext = GetArchiveExtension(name) ?? Path.GetExtension(name);
        string stem = name[..^ext.Length];

        for (int i = 2; ; i++)
        {
            string candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }
}
