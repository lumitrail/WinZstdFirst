using System.Text;

namespace WinZstdFirst.Core;

/// <summary>
/// tar 엔트리 이름을 Windows에서 안전한 상대 경로로 바꾼다.
/// - ".." 이 들어간 경로(디렉터리 탈출)는 거부한다.
/// - 앞의 "/"는 떼고 상대 경로로 푼다(GNU tar와 동일).
/// - Windows에서 쓸 수 없는 문자/예약 이름/끝의 점·공백은 바꾼다.
/// </summary>
public static class EntryPathSanitizer
{
    // OS와 무관하게 항상 Windows 규칙을 적용한다(테스트 결과가 OS에 따라 달라지지 않도록).
    private static readonly char[] InvalidChars = ['<', '>', ':', '"', '|', '?', '*'];

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public enum Result
    {
        Ok,
        Modified,
        Rejected,
    }

    /// <param name="entryName">tar 안의 이름.</param>
    /// <param name="relativePath">OS 구분자를 쓰는 상대 경로. 거부되면 빈 문자열.</param>
    public static Result TrySanitize(string entryName, out string relativePath)
    {
        relativePath = "";
        if (string.IsNullOrEmpty(entryName)) return Result.Rejected;

        bool modified = false;
        var segments = new List<string>();

        // Windows에서는 '\'도 경로 구분자로 해석되므로 tar 이름의 '\'도 구분자로 취급해 탈출을 막는다.
        foreach (var raw in entryName.Split('/', '\\'))
        {
            if (raw.Length == 0 || raw == ".") continue;
            if (raw == "..") return Result.Rejected;

            string seg = SanitizeSegment(raw);
            if (seg != raw) modified = true;
            segments.Add(seg);
        }

        if (segments.Count == 0) return Result.Rejected;
        if (entryName.StartsWith('/') || entryName.StartsWith('\\')) modified = true;

        relativePath = string.Join(Path.DirectorySeparatorChar, segments);
        return modified ? Result.Modified : Result.Ok;
    }

    private static string SanitizeSegment(string segment)
    {
        var sb = new StringBuilder(segment.Length);
        foreach (char c in segment)
            sb.Append(c < 32 || Array.IndexOf(InvalidChars, c) >= 0 ? '_' : c);

        // Windows는 끝의 점/공백을 조용히 지워버리므로 미리 바꿔서 이름 충돌을 막는다.
        int end = sb.Length;
        while (end > 0 && (sb[end - 1] == '.' || sb[end - 1] == ' ')) end--;
        if (end < sb.Length)
        {
            for (int i = end; i < sb.Length; i++) sb[i] = '_';
        }

        string result = sb.ToString();

        // "CON", "con.txt" 같은 장치 이름은 앞에 '_'를 붙인다.
        string stem = result.Split('.')[0];
        if (ReservedNames.Contains(stem)) result = "_" + result;

        return result;
    }
}
