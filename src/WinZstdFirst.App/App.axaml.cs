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
            desktop.MainWindow = CreateStartupWindow(Startup);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static Window CreateStartupWindow(StartupCommand cmd) => cmd.Verb switch
    {
        Verb.Compress => new CompressWindow(cmd.Paths),
        Verb.CompressQuick => new ProgressWindow(Operations.QuickCompress(cmd.Paths), autoCloseOnCleanSuccess: true),
        Verb.Extract => new ExtractWindow(cmd.Paths[0]),
        Verb.ExtractQuick => new ProgressWindow(Operations.QuickExtract(cmd.Paths[0]), autoCloseOnCleanSuccess: true),
        Verb.Open => new ExplorerWindow(cmd.Paths[0]),
        _ => new MainWindow(cmd.Message),
    };
}
