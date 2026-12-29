using Avalonia;
using WinZstdFirst.Core;

namespace WinZstdFirst.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        Localization.Initialize(); // 인자 오류 메시지도 번역되도록 가장 먼저 한다.
        var command = StartupCommand.Parse(args);

        if (command.PipeName is { } pipeName)
        {
            // 셸 확장 DLL이 실행한 경우: 선택 목록 전체가 파이프로 한 번에 온다. 모을 필요가 없다.
            var paths = command.Paths.Concat(ShellPipe.ReadPaths(pipeName)).ToList();
            command = paths.Count == 0
                ? StartupCommand.Home with { Message = L.T("탐색기에서 경로 목록을 받지 못했습니다.") }
                : command with { Paths = paths };
        }
        // 레지스트리 verb로 실행된 경우: 탐색기에서 여러 항목을 고르면 항목마다 프로세스가 뜨므로,
        // UI를 띄우기 전에 하나로 모은다.
        else if (command.Verb is Verb.Compress or Verb.CompressQuick)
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
        if (!OperatingSystem.IsWindows()) return StartupCommand.Home with { Message = L.T("Windows에서만 지원합니다.") };
        try
        {
            if (verb == Verb.Register)
                return StartupCommand.Home with { Message = ShellIntegration.RegisterAndDescribe() };
            ShellIntegration.Unregister();
            return StartupCommand.Home with { Message = L.T("탐색기 우클릭 메뉴를 해제했습니다.") };
        }
        catch (Exception ex)
        {
            return StartupCommand.Home with { Message = L.T("우클릭 메뉴 처리 실패: {0}", ex.Message) };
        }
    }

    // Avalonia 디자이너가 사용한다.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
