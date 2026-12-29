using System.Security;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace WinZstdFirst.App;

/// <summary>
/// Windows 알림(토스트). 진행 창이 자동으로 닫힐 때 결과를 알려준다.
/// 알림은 프로세스가 끝난 뒤에도 알림 센터에 남고, 누르면 결과 폴더가 열린다
/// (프로토콜 실행 방식이라 이 앱이 떠 있을 필요가 없다).
/// </summary>
internal static class Notifier
{
    /// <summary>
    /// 패키지(MSIX)가 아닌 앱이 알림을 보내려면 AppUserModelID가 등록되어 있어야 한다.
    /// 시작 메뉴 바로 가기 대신 HKCU 레지스트리에 등록한다(설치 과정이 없는 단일 exe라서).
    /// </summary>
    private const string AppId = "WinZstdFirst.App";

    /// <param name="openFolder">알림을 누르면 열 폴더. null이면 눌러도 아무 일도 없다.</param>
    public static void Show(string title, string body, string? openFolder)
    {
        try
        {
            EnsureRegistered();

            string launch = openFolder is null
                ? ""
                : $" activationType=\"protocol\" launch=\"{SecurityElement.Escape(ToFileUri(openFolder))}\"";
            var xml = new XmlDocument();
            xml.LoadXml(
                $"<toast{launch}><visual><binding template=\"ToastGeneric\">" +
                $"<text>{SecurityElement.Escape(title)}</text>" +
                $"<text>{SecurityElement.Escape(body)}</text>" +
                "</binding></visual></toast>");

            ToastNotificationManager.CreateToastNotifier(AppId).Show(new ToastNotification(xml));
        }
        catch
        {
            // 알림은 부가 기능이다. 실패해도(알림이 꺼져 있음, 구형 Windows 등) 작업 결과에는 영향이 없다.
        }
    }

    /// <summary>
    /// 폴더 경로를 file: 주소로 바꾼다. 한글 같은 비ASCII 문자는 <b>그대로 둔다</b>:
    /// <see cref="Uri.AbsoluteUri"/>처럼 %ED%8F%B4… 로 바꾸면 Windows 셸이 폴더를 찾지 못한다(확인함).
    /// 주소에서 뜻이 있는 ASCII 문자(공백, #, % 등)만 %XX로 바꾼다.
    /// </summary>
    internal static string ToFileUri(string path)
    {
        var sb = new System.Text.StringBuilder("file:///");
        foreach (char c in Path.GetFullPath(path))
        {
            if (c == '\\') sb.Append('/');
            else if (c > 0x7F || char.IsAsciiLetterOrDigit(c) || "/:-._~!$&'()*+,;=@".Contains(c)) sb.Append(c);
            else sb.Append('%').Append(((int)c).ToString("X2"));
        }
        return sb.ToString();
    }

    private const string RegistrationKey = $@"Software\Classes\AppUserModelId\{AppId}";

    /// <summary>
    /// Windows가 이 앱의 알림을 처음 받을 때 스스로 만드는 키. 알림 통계와, 사용자가 Windows 설정에서
    /// 이 앱의 알림을 켜고 끈 선택이 들어 있다. 우리가 만들지는 않지만 [해제]할 때 함께 지운다(확정).
    /// 그래서 알림을 꺼 둔 사용자가 [해제] 뒤에도 프로그램을 계속 쓰면 알림이 다시 켜진 상태로 시작한다.
    /// </summary>
    private const string WindowsSettingsKey = $@"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\{AppId}";

    private static string IconPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinZstdFirst", "app.png");

    /// <summary>
    /// 알림을 보내려고 남긴 것을 지운다: 알림 센터에 남은 이 앱의 알림, 레지스트리 등록, 꺼내 둔 아이콘 파일,
    /// Windows가 만든 이 앱의 알림 설정 키.
    /// 우클릭 메뉴를 [해제]할 때 함께 부른다(exe를 지우기 전에 누르는 버튼이라서).
    /// 그 뒤에 알림을 다시 보내게 되면 <see cref="EnsureRegistered"/>가 다시 만든다. 예외를 던지지 않는다.
    /// </summary>
    public static void Unregister()
    {
        try
        {
            // 등록을 지우기 전에 한다. 등록이 없으면 이름도 아이콘도 없는 알림이 알림 센터에 남는다.
            ToastNotificationManager.History.Clear(AppId);
        }
        catch
        {
            // 알림을 보낸 적이 없거나 알림을 쓸 수 없는 환경
        }

        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(RegistrationKey, throwOnMissingSubKey: false);
            Registry.CurrentUser.DeleteSubKeyTree(WindowsSettingsKey, throwOnMissingSubKey: false);
            File.Delete(IconPath); // 없는 파일이면 아무 일도 없다.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // 남아도 해가 없다. 다음 [해제] 때 다시 시도한다.
        }
    }

    private static void EnsureRegistered()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RegistrationKey);
        if (key.GetValue("DisplayName") is null) key.SetValue("DisplayName", "WinZstdFirst");

        // 알림에 보일 아이콘은 디스크의 이미지 파일이어야 한다. exe 안의 PNG를 한 번 꺼내 둔다.
        try
        {
            string icon = IconPath;
            string dir = Path.GetDirectoryName(icon)!;
            using var source = Avalonia.Platform.AssetLoader.Open(new Uri("avares://WinZstdFirst/Assets/app.png"));
            if (!File.Exists(icon) || new FileInfo(icon).Length != source.Length)
            {
                Directory.CreateDirectory(dir);
                using var target = File.Create(icon);
                source.CopyTo(target);
            }
            if (key.GetValue("IconUri") as string != icon) key.SetValue("IconUri", icon);
        }
        catch
        {
            // 아이콘이 없어도 알림은 뜬다.
        }
    }
}
