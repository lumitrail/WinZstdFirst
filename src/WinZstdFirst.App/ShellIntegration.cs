using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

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
    private static readonly string[] ArchiveExtensions = [".zst", ".tzst", ".wze"];

    private sealed record VerbSpec(string Id, string Label, string Command, bool MultiSelect);

    private static readonly VerbSpec[] CompressVerbs =
    [
        new("Compress", "tar.zst로 압축...", "compress", true),
        new("CompressQuick", "tar.zst로 바로 압축", "compress-quick", true),
    ];

    private static readonly VerbSpec[] ArchiveVerbs =
    [
        new("ExtractQuick", "여기에 풀기 (이름 폴더)", "extract-quick", false),
        new("Extract", "압축 풀기...", "extract", false),
        new("Open", "tar.zst 내용 보기", "open", false),
    ];

    private static IEnumerable<string> VerbKeys()
    {
        foreach (var target in new[] { "*", "Directory" })
            foreach (var v in CompressVerbs)
                yield return $@"{ClassesRoot}\{target}\shell\{Prefix}{v.Id}";
        foreach (var ext in ArchiveExtensions)
            foreach (var v in ArchiveVerbs)
                yield return $@"{ClassesRoot}\SystemFileAssociations\{ext}\shell\{Prefix}{v.Id}";
    }

    public static bool IsRegistered()
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{ClassesRoot}\*\shell\{Prefix}{CompressVerbs[0].Id}");
        return key is not null;
    }

    public static void Register()
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("실행 파일 경로를 알 수 없습니다.");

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
