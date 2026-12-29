namespace WinZstdFirst.Core;

/// <summary>아카이브 파일명/출력 경로 규칙.</summary>
public static class ArchiveNaming
{
    public const string Extension = ".tar.zst";

    // 긴 것부터 검사해야 ".tar.zst"가 ".zst"보다 먼저 잡힌다.
    private static readonly string[] KnownExtensions =
    [
        ".tar.zst",
        ".tar.zstd",
        ".tzst",
        ".zstd",
        ".zst",
    ];

    /// <summary>
    /// 일반 .zst(tar 아님)를 풀었을 때의 파일 이름. 안에 이름이 없으므로 압축 파일 이름에서 만든다.
    /// "data.bin.zst" → "data.bin", "data.tar.zst"/"data.tzst" → "data.tar", 그 외 → 이름 뒤에 ".out".
    /// </summary>
    public static string GetSingleFileName(string archivePath)
    {
        string name = Path.GetFileName(archivePath);
        foreach (var ext in new[] { ".zstd", ".zst" })
            if (name.Length > ext.Length && name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return name[..^ext.Length];
        if (name.Length > 5 && name.EndsWith(".tzst", StringComparison.OrdinalIgnoreCase))
            return name[..^5] + ".tar";
        return name + ".out";
    }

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

    /// <summary>
    /// 빠른 압축 해제 대상 폴더: "dir/data.tar.zst" → "dir/data".
    /// <paramref name="parentDirectory"/>를 주면 압축 파일 옆이 아니라 그 폴더 아래에 만든다(드래그 앤 드롭의 "여기에").
    /// </summary>
    public static string GetQuickExtractDirectory(string archivePath, string? parentDirectory = null)
    {
        string full = Path.GetFullPath(archivePath);
        string parent = parentDirectory is not null
            ? Path.GetFullPath(parentDirectory)
            : Path.GetDirectoryName(full) ?? throw new ArchiveException(ArchiveErrorKind.DestinationNotFound, full);
        string baseName = GetArchiveBaseName(full);
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "extracted";
        return Path.Combine(parent, baseName);
    }

    /// <summary>
    /// 빠른 압축 시 출력 경로.
    /// 대상 1개면 그 파일(확장자 제외)/폴더 이름, 여러 개면 상위 폴더 이름. 출력 위치는 원본이 있는 폴더.
    /// <paramref name="outputDirectory"/>를 주면 이름 규칙은 그대로 두고 위치만 그 폴더로 바꾼다(드래그 앤 드롭의 "여기에").
    /// </summary>
    public static string GetQuickArchivePath(IReadOnlyList<string> sources, string? outputDirectory = null)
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

        string outputParent = outputDirectory is not null ? Path.GetFullPath(outputDirectory) : parent;
        return Path.Combine(outputParent, baseName + Extension);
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
