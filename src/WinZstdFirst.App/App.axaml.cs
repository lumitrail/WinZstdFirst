using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using WinZstdFirst.App.Views;

namespace WinZstdFirst.App;

public partial class App : Application
{
    internal static StartupCommand Startup { get; set; } = StartupCommand.Home;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 창을 바꿔 띄우는 흐름(설정 창 → 진행 창)이 있으므로 마지막 창이 닫힐 때 종료한다.
            desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
            // 모든 창의 제목 표시줄 우클릭 메뉴에 "정보"를 넣는다.
            Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => SystemMenu.Attach(window));
            desktop.MainWindow = CreateStartupWindow(Startup);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static Window CreateStartupWindow(StartupCommand cmd) => cmd.Verb switch
    {
        Verb.Compress => new CompressWindow(cmd.Paths, cmd.TargetDirectory),
        Verb.CompressQuick => new ProgressWindow(Operations.QuickCompress(cmd.Paths, cmd.TargetDirectory), autoCloseOnCleanSuccess: true),
        Verb.Extract => new ExtractWindow(cmd.Paths[0]),
        // --to 없이는 압축 파일 옆의 이름 폴더에 푼다. --to만 있으면 그 폴더에 바로, --subfolder가 붙으면 그 아래 이름 폴더에 푼다.
        Verb.ExtractQuick => new ProgressWindow(
            Operations.QuickExtract(cmd.Paths[0], cmd.TargetDirectory, intoNamedFolder: cmd.TargetDirectory is null || cmd.Subfolder),
            autoCloseOnCleanSuccess: true),
        Verb.Open => new ExplorerWindow(cmd.Paths[0]),
        _ => new MainWindow(cmd.Message),
    };
}
