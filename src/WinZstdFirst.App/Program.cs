using Avalonia;

namespace WinZstdFirst.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var command = StartupCommand.Parse(args);

        // 탐색기에서 여러 항목을 고르면 항목마다 프로세스가 뜨므로, UI를 띄우기 전에 하나로 모은다.
        if (command.Verb is Verb.Compress or Verb.CompressQuick)
        {
            var collected = SingleInstanceCollector.Collect(command.Verb.ToString(), command.Paths);
            if (collected is null) return; // 다른 인스턴스에 넘겼다.
            command = command with { Paths = collected };
        }

        if (command.Verb is Verb.Register or Verb.Unregister)
            command = RunShellRegistration(command.Verb);

        App.Startup = command;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    private static StartupCommand RunShellRegistration(Verb verb)
    {
        if (!OperatingSystem.IsWindows()) return StartupCommand.Home with { Message = "Windows에서만 지원합니다." };
        try
        {
            if (verb == Verb.Register) ShellIntegration.Register();
            else ShellIntegration.Unregister();
            return StartupCommand.Home with
            {
                Message = verb == Verb.Register ? "탐색기 우클릭 메뉴를 등록했습니다." : "탐색기 우클릭 메뉴를 해제했습니다.",
            };
        }
        catch (Exception ex)
        {
            return StartupCommand.Home with { Message = "우클릭 메뉴 처리 실패: " + ex.Message };
        }
    }

    // Avalonia 디자이너가 사용한다.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
