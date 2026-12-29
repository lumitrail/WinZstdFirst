using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WinZstdFirst.Core;

namespace WinZstdFirst.App.Views;

/// <summary>
/// 프로그램 정보와 오픈소스 라이선스 고지. 제목 표시줄 우클릭 메뉴(<see cref="SystemMenu"/>)에서 연다.
/// 라이선스 원문은 exe 안의 리소스(Licenses\*.txt)다. 각 파일의 첫 줄이 목록에 보이는 이름이다.
/// </summary>
internal sealed class AboutWindow : Window
{
    private const string ResourcePrefix = "Licenses/";

    public AboutWindow()
    {
        Title = L.T("WinZstdFirst 정보");
        Width = 620;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var notices = LoadNotices();
        var licenseText = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 260,
            FontSize = 12,
        };
        var picker = new ComboBox
        {
            ItemsSource = notices.Select(n => n.Title).ToList(),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedIndex < 0) return;
            licenseText.Text = notices[picker.SelectedIndex].Text;
            licenseText.CaretIndex = 0;
        };
        picker.SelectedIndex = notices.Count > 0 ? 0 : -1;

        var close = new Button
        {
            Content = L.T("확인"),
            MinWidth = 88,
            HorizontalAlignment = HorizontalAlignment.Right,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsDefault = true,
            IsCancel = true,
        };
        close.Classes.Add("accent");
        close.Click += (_, _) => Close();

        var hint = new TextBlock { Text = L.T("임시 파일 없이 스트림으로 .tar.zst를 만들고 풉니다.") };
        hint.Classes.Add("hint");
        var copyright = new TextBlock
        {
            Text = typeof(AboutWindow).Assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright,
        };
        copyright.Classes.Add("hint");
        var noticeHint = new TextBlock { Text = L.T("이 프로그램과, 여기에 들어 있는 오픈소스 소프트웨어의 라이선스입니다.") };
        noticeHint.Classes.Add("hint");
        var section = new TextBlock { Text = L.T("오픈소스 라이선스") };
        section.Classes.Add("section");

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "WinZstdFirst", FontSize = 22, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = L.T("버전 {0}", AppVersion) },
                hint,
                copyright,
                new Separator(),
                section,
                noticeHint,
                picker,
                licenseText,
                close,
            },
        };
    }

    /// <summary>csproj/Directory.Build.props의 Version. 빌드가 뒤에 붙이는 "+커밋 해시"는 뗀다.</summary>
    private static string AppVersion
    {
        get
        {
            var assembly = typeof(AboutWindow).Assembly;
            string? version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (string.IsNullOrEmpty(version)) return assembly.GetName().Version?.ToString(3) ?? "?";
            int plus = version.IndexOf('+');
            return plus < 0 ? version : version[..plus];
        }
    }

    private static List<(string Title, string Text)> LoadNotices()
    {
        var assembly = typeof(AboutWindow).Assembly;
        var result = new List<(string, string)>();
        // 맨 앞은 이 프로그램의 라이선스(저장소의 LICENSE 파일)다.
        using (var own = assembly.GetManifestResourceStream("License.txt"))
        {
            if (own is not null)
            {
                using var reader = new StreamReader(own);
                result.Add(("WinZstdFirst — MIT", reader.ReadToEnd()));
            }
        }
        // 파일 이름 앞의 숫자 순서대로 보여준다.
        foreach (string name in assembly.GetManifestResourceNames()
                     .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal))
                     .Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is null) continue;
            using var reader = new StreamReader(stream);
            string title = reader.ReadLine() ?? name;
            result.Add((title, reader.ReadToEnd()));
        }
        return result;
    }
}
