using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Win32;
using WinZstdFirst.Core;

namespace WinZstdFirst.App;

/// <summary>
/// 탐색기 우클릭 메뉴 등록/해제. 관리자 권한이 필요 없도록 HKCU에만 쓴다.
/// Windows 11에서는 고전 메뉴("더 많은 옵션 표시", Shift+F10) 안에 나타난다.
///
/// 메뉴는 두 가지 방식으로 나뉜다(docs/SHELL-EXTENSION-DESIGN.md).
///   - 셸 확장 DLL: 압축 메뉴와 우클릭 드래그 앤 드롭 메뉴. DLL은 exe 안에 리소스로 들어 있고 등록할 때 디스크로 꺼낸다.
///   - 레지스트리 verb: 압축 파일의 풀기·내용 보기 메뉴.
/// DLL을 등록하지 못하면 압축 메뉴도 verb로 등록한다(대비책). 이때 드래그 앤 드롭 메뉴는 없다.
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

    // ---- 셸 확장 DLL. 아래 값들은 src/WinZstdFirst.Shell/WinZstdShell.cpp와 같아야 한다. ----

    private const string ContextMenuClsid = "{BF30C01B-4662-4D28-932E-5220B4F11B68}";
    private const string DragDropClsid = "{31822819-4655-44EF-80DC-93FF889D529F}";
    private const string HandlerName = "WinZstdFirst";

    /// <summary>DLL이 exe 경로와 메뉴 글자를 읽는 곳.</summary>
    private const string ShellSettingsKey = @"Software\WinZstdFirst\Shell";

    /// <summary>exe 안에 들어 있는 DLL의 리소스 이름(csproj의 LogicalName).</summary>
    private const string DllResourceName = "WinZstdShell.dll";

    private static readonly (string Target, string Kind, string Clsid)[] Handlers =
    [
        ("*", "ContextMenuHandlers", ContextMenuClsid),
        ("Directory", "ContextMenuHandlers", ContextMenuClsid),
        ("Directory", "DragDropHandlers", DragDropClsid),
        ("Drive", "DragDropHandlers", DragDropClsid),
    ];

    /// <summary>DLL이 메뉴에 쓰는 글자(값 이름 → 글자). [등록]할 때의 언어로 기록된다.</summary>
    private static (string Name, string Label)[] ShellLabels() =>
    [
        ("Compress", L.T("tar.zst로 압축...")),
        ("CompressQuick", L.T("tar.zst로 바로 압축")),
        ("CompressHere", L.T("여기에 tar.zst로 압축")),
        ("CompressHereDialog", L.T("여기에 압축...")),
        ("ExtractHere", L.T("여기에 풀기")),
        ("ExtractHereSubfolder", L.T("여기에 풀기 (이름 폴더)")),
    ];

    private static readonly Lazy<byte[]?> EmbeddedDll = new(() =>
    {
        using var stream = typeof(ShellIntegration).Assembly.GetManifestResourceStream(DllResourceName);
        if (stream is null) return null;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    });

    private static string ShellDllDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinZstdFirst");

    /// <summary>
    /// DLL을 꺼낼 경로. 파일 이름에 내용의 해시를 넣는다: 탐색기가 잡고 있는 DLL은 덮어쓸 수 없으므로,
    /// 내용이 바뀌면 새 이름으로 꺼내고 레지스트리만 바꾼다(탐색기를 다시 시작하지 않아도 된다).
    /// </summary>
    private static string? ExpectedDllPath =>
        EmbeddedDll.Value is { } dll
            ? Path.Combine(ShellDllDirectory, $"WinZstdShell.{Convert.ToHexString(SHA256.HashData(dll), 0, 8)}.dll")
            : null;

    private static IEnumerable<string> CompressVerbKeys()
    {
        foreach (var target in new[] { "*", "Directory" })
            foreach (var v in CompressVerbs)
                yield return $@"{ClassesRoot}\{target}\shell\{Prefix}{v.Id}";
    }

    private static IEnumerable<string> ArchiveVerbKeys()
    {
        foreach (var ext in ArchiveExtensions.Concat(LegacyExtensions))
            foreach (var v in ArchiveVerbs)
                yield return $@"{ClassesRoot}\SystemFileAssociations\{ext}\shell\{Prefix}{v.Id}";
    }

    private static IEnumerable<string> ShellExtensionKeys()
    {
        foreach (var (target, kind, _) in Handlers)
            yield return $@"{ClassesRoot}\{target}\shellex\{kind}\{HandlerName}";
        yield return $@"{ClassesRoot}\CLSID\{ContextMenuClsid}";
        yield return $@"{ClassesRoot}\CLSID\{DragDropClsid}";
        yield return ShellSettingsKey;
    }

    public static bool IsRegistered() => GetRegisteredExePath() is not null;

    /// <summary>우클릭 메뉴에 등록된 exe 경로. 등록되어 있지 않으면 null.</summary>
    public static string? GetRegisteredExePath()
    {
        // 풀기·내용 보기 verb는 두 방식 모두에서 등록되므로 이것으로 판단한다.
        using var key = Registry.CurrentUser.OpenSubKey(
            $@"{ClassesRoot}\SystemFileAssociations\{ArchiveExtensions[0]}\shell\{Prefix}{ArchiveVerbs[^1].Id}\command");
        if (key?.GetValue("") is not string command) return null;

        // 명령 형식: "C:\경로\WinZstdFirst.exe" open "%1"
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

    /// <summary>
    /// 이 exe에 들어 있는 셸 확장 DLL이 그대로 등록되어 있는지. false면 [다시 등록]으로 드래그 앤 드롭 메뉴를 추가할 수 있다.
    /// DLL이 들어 있지 않은 빌드(개발용)에서는 더 등록할 것이 없으므로 true다.
    /// </summary>
    public static bool IsShellExtensionCurrent()
    {
        if (ExpectedDllPath is not { } expected) return true;
        using var key = Registry.CurrentUser.OpenSubKey($@"{ClassesRoot}\CLSID\{DragDropClsid}\InprocServer32");
        return key?.GetValue("") is string registered
               && string.Equals(registered, expected, StringComparison.OrdinalIgnoreCase)
               && File.Exists(registered);
    }

    /// <returns>
    /// null이면 셸 확장 DLL까지 등록했다. 아니면 DLL을 등록하지 못한 이유이고,
    /// 이때는 대비책으로 압축 메뉴를 verb로 등록했다(드래그 앤 드롭 메뉴는 없다).
    /// </returns>
    public static string? Register()
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException(L.T("실행 파일 경로를 알 수 없습니다."));

        // 예전 등록(다른 방식, 없어진 확장자 등)을 먼저 지우고 현재 exe 경로로 다시 쓴다.
        // 같은 메뉴가 두 방식으로 동시에 등록되면 항목이 두 번 나온다.
        DeleteKeys(CompressVerbKeys().Concat(ArchiveVerbKeys()).Concat(ShellExtensionKeys()));

        string? fallbackReason = TryRegisterShellExtension(exe);
        if (fallbackReason is not null)
        {
            DeleteKeys(ShellExtensionKeys()); // 쓰다 만 키를 남기지 않는다.
            foreach (var target in new[] { "*", "Directory" })
                foreach (var v in CompressVerbs)
                    WriteVerb($@"{ClassesRoot}\{target}\shell\{Prefix}{v.Id}", v, exe);
        }

        foreach (var ext in ArchiveExtensions)
            foreach (var v in ArchiveVerbs)
                WriteVerb($@"{ClassesRoot}\SystemFileAssociations\{ext}\shell\{Prefix}{v.Id}", v, exe);

        NotifyShell();
        return fallbackReason;
    }

    /// <summary>등록하고, 사용자에게 보여줄 결과 문장을 돌려준다.</summary>
    public static string RegisterAndDescribe()
    {
        string? fallbackReason = Register();
        return fallbackReason is null
            ? L.T("탐색기 우클릭 메뉴를 등록했습니다.")
            : L.T("탐색기 우클릭 메뉴를 등록했습니다.") + " " +
              L.T("셸 확장 DLL은 등록하지 못해 드래그 앤 드롭 메뉴는 빠졌습니다: {0}", fallbackReason);
    }

    public static void Unregister()
    {
        // 어느 방식으로 등록했는지 따지지 않고 두 방식의 키를 모두 지운다.
        DeleteKeys(CompressVerbKeys().Concat(ArchiveVerbKeys()).Concat(ShellExtensionKeys()));
        NotifyShell();
        DeleteShellDlls(except: null); // 탐색기가 잡고 있는 파일은 남는다. 다음 등록/해제 때 다시 시도한다.

        // [해제]는 exe를 지우기 전에 누르는 버튼이다. 알림용으로 남긴 것도 여기서 지운다.
        Notifier.Unregister();
        try
        {
            // 비어 있을 때만 지워진다(DLL이 남아 있으면 폴더도 남는다).
            if (Directory.Exists(ShellDllDirectory)) Directory.Delete(ShellDllDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void DeleteKeys(IEnumerable<string> keys)
    {
        foreach (var key in keys)
            Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
    }

    /// <returns>성공하면 null, 실패하면 이유.</returns>
    private static string? TryRegisterShellExtension(string exe)
    {
        try
        {
            if (EmbeddedDll.Value is not { } dll || ExpectedDllPath is not { } dllPath)
                return L.T("이 빌드에는 셸 확장 DLL이 들어 있지 않습니다.");

            // 이름에 내용의 해시가 들어 있으므로, 같은 이름의 파일이 있으면 이미 같은 내용이다.
            Directory.CreateDirectory(ShellDllDirectory);
            if (!File.Exists(dllPath) || new FileInfo(dllPath).Length != dll.Length)
                File.WriteAllBytes(dllPath, dll);
            DeleteShellDlls(except: dllPath);

            // 탐색기가 로드하지 못할 DLL을 미리 걸러낸다.
            if (ProbeShellDll(dllPath) is { } probeError) return probeError;

            using (var settings = Registry.CurrentUser.CreateSubKey(ShellSettingsKey))
            {
                settings.SetValue("ExePath", exe);
                foreach (var (name, label) in ShellLabels()) settings.SetValue(name, label);
            }

            foreach (var clsid in new[] { ContextMenuClsid, DragDropClsid })
            {
                using var key = Registry.CurrentUser.CreateSubKey($@"{ClassesRoot}\CLSID\{clsid}");
                key.SetValue("", "WinZstdFirst Shell Extension");
                using var server = key.CreateSubKey("InprocServer32");
                server.SetValue("", dllPath);
                server.SetValue("ThreadingModel", "Apartment");
            }

            foreach (var (target, kind, clsid) in Handlers)
            {
                using var key = Registry.CurrentUser.CreateSubKey($@"{ClassesRoot}\{target}\shellex\{kind}\{HandlerName}");
                key.SetValue("", clsid);
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return ex.Message;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DllGetClassObjectFn(in Guid clsid, in Guid iid, out IntPtr factory);

    /// <summary>DLL을 직접 로드해서 두 클래스의 팩토리를 받아 본다. 문제가 없으면 null.</summary>
    private static string? ProbeShellDll(string dllPath)
    {
        if (!NativeLibrary.TryLoad(dllPath, out IntPtr module))
            return L.T("셸 확장 DLL을 로드하지 못했습니다.");
        try
        {
            if (!NativeLibrary.TryGetExport(module, "DllGetClassObject", out IntPtr export))
                return L.T("셸 확장 DLL을 로드하지 못했습니다.");

            var getClassObject = Marshal.GetDelegateForFunctionPointer<DllGetClassObjectFn>(export);
            var classFactoryIid = new Guid("00000001-0000-0000-C000-000000000046"); // IClassFactory
            foreach (var clsid in new[] { ContextMenuClsid, DragDropClsid })
            {
                int hr = getClassObject(new Guid(clsid), classFactoryIid, out IntPtr factory);
                if (hr != 0 || factory == IntPtr.Zero)
                    return L.T("셸 확장 DLL을 로드하지 못했습니다.") + $" (0x{hr:X8})";
                Marshal.Release(factory);
            }
            return null;
        }
        finally
        {
            NativeLibrary.Free(module);
        }
    }

    /// <summary>꺼내 둔 DLL 파일을 지운다. 탐색기가 잡고 있어 못 지우는 것은 그냥 둔다.</summary>
    private static void DeleteShellDlls(string? except)
    {
        try
        {
            if (!Directory.Exists(ShellDllDirectory)) return;
            foreach (var file in Directory.EnumerateFiles(ShellDllDirectory, "WinZstdShell.*.dll"))
            {
                if (except is not null && string.Equals(file, except, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    File.Delete(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 사용 중: 다음 기회에 지운다.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 정리 실패는 무시
        }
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
