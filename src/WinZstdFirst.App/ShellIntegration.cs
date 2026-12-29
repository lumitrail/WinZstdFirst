using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using WinZstdFirst.Core;

namespace WinZstdFirst.App;

/// <summary>
/// 탐색기 우클릭 메뉴 등록/해제. 관리자 권한이 필요 없도록 HKCU에만 쓴다.
/// Windows 11에서는 고전 메뉴("더 많은 옵션 표시", Shift+F10) 안에 나타난다.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ShellIntegration
{
    private const string ClassesRoot = @"Software\Classes";
    private const string Prefix = "WinZstdFirst.";
    private static readonly string[] ArchiveExtensions = [".zst", ".tzst"];

    /// <summary>예전 버전이 등록했던 확장자. 해제할 때 함께 지운다.</summary>
    private static readonly string[] LegacyExtensions = [".wze"];

    private sealed record VerbSpec(string Id, string Label, string Command, bool MultiSelect);

    private static readonly VerbSpec[] CompressVerbs =
    [
        new("Compress", L.T("tar.zst로 압축..."), "compress", true),
        new("CompressQuick", L.T("tar.zst로 바로 압축"), "compress-quick", true),
    ];

    private static readonly VerbSpec[] ArchiveVerbs =
    [
        new("ExtractQuick", L.T("여기에 풀기 (이름 폴더)"), "extract-quick", false),
        new("Extract", L.T("압축 풀기..."), "extract", false),
        new("Open", L.T("tar.zst 내용 보기"), "open", false),
    ];

    private static IEnumerable<string> VerbKeys()
    {
        foreach (var target in new[] { "*", "Directory" })
            foreach (var v in CompressVerbs)
                yield return $@"{ClassesRoot}\{target}\shell\{Prefix}{v.Id}";
        foreach (var ext in ArchiveExtensions.Concat(LegacyExtensions))
            foreach (var v in ArchiveVerbs)
                yield return $@"{ClassesRoot}\SystemFileAssociations\{ext}\shell\{Prefix}{v.Id}";
    }

    public static bool IsRegistered() => GetRegisteredExePath() is not null;

    /// <summary>우클릭 메뉴에 등록된 exe 경로. 등록되어 있지 않으면 null.</summary>
    public static string? GetRegisteredExePath()
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{ClassesRoot}\*\shell\{Prefix}{CompressVerbs[0].Id}\command");
        if (key?.GetValue("") is not string command) return null;

        // 명령 형식: "C:\경로\WinZstdFirst.exe" compress "%1"
        command = command.TrimStart();
        if (command.StartsWith('"'))
        {
            int end = command.IndexOf('"', 1);
            return end > 1 ? command[1..end] : "";
        }
        int space = command.IndexOf(' ');
        return space < 0 ? command : command[..space];
    }

    /// <summary>등록된 exe가 지금 실행 중인 exe와 같은지(옮기거나 새로 배포한 뒤에는 달라진다).</summary>
    public static bool IsRegisteredToCurrentExe() =>
        GetRegisteredExePath() is { } registered
        && Environment.ProcessPath is { } current
        && string.Equals(Path.GetFullPath(registered), Path.GetFullPath(current), StringComparison.OrdinalIgnoreCase);

    public static void Register()
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException(L.T("실행 파일 경로를 알 수 없습니다."));

        // 예전 버전이 남긴 항목(없어진 확장자 등)을 먼저 지우고 현재 exe 경로로 다시 쓴다.
        foreach (var key in VerbKeys())
            Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);

        foreach (var target in new[] { "*", "Directory" })
            foreach (var v in CompressVerbs)
                WriteVerb($@"{ClassesRoot}\{target}\shell\{Prefix}{v.Id}", v, exe);

        foreach (var ext in ArchiveExtensions)
            foreach (var v in ArchiveVerbs)
                WriteVerb($@"{ClassesRoot}\SystemFileAssociations\{ext}\shell\{Prefix}{v.Id}", v, exe);

        NotifyShell();
    }

    public static void Unregister()
    {
        foreach (var key in VerbKeys())
            Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        NotifyShell();
    }

    private static void WriteVerb(string keyPath, VerbSpec verb, string exe)
    {
        using var key = Registry.CurrentUser.CreateSubKey(keyPath);
        key.SetValue("MUIVerb", verb.Label);
        key.SetValue("Icon", $"\"{exe}\",0");
        // Player: 여러 개 선택 시 15개 제한 없이 항목마다 실행된다(SingleInstanceCollector가 모은다).
        if (verb.MultiSelect) key.SetValue("MultiSelectModel", "Player");
        using var cmd = key.CreateSubKey("command");
        cmd.SetValue("", $"\"{exe}\" {verb.Command} \"%1\"");
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    private static void NotifyShell() => SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
}
