using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;
using WinZstdFirst.App.Views;
using WinZstdFirst.Core;

namespace WinZstdFirst.App;

/// <summary>
/// 제목 표시줄 우클릭 메뉴(시스템 메뉴, Alt+Space)의 '닫기' 위에 "WinZstdFirst 정보"를 넣는다.
/// Avalonia에는 이 메뉴를 고치는 기능이 없어서 Win32 API를 직접 부른다.
/// </summary>
internal static class SystemMenu
{
    private const uint WM_SYSCOMMAND = 0x0112;
    private const uint MF_STRING = 0x0000;
    private const uint MF_SEPARATOR = 0x0800;
    private const uint MF_BYCOMMAND = 0x0000;
    private const uint SC_CLOSE = 0xF060;
    // 시스템 메뉴의 사용자 항목 ID는 0xF000보다 작아야 하고, 아래 4비트는 Windows가 쓴다.
    private const int AboutCommandId = 0x1000;

    /// <summary>창이 열린 뒤(핸들이 생긴 뒤)에 부른다. 대화상자(주인 창이 있는 창)에는 넣지 않는다.</summary>
    public static void Attach(Window window)
    {
        if (window.Owner is not null || window is AboutWindow) return;
        if (window.TryGetPlatformHandle()?.Handle is not { } hwnd || hwnd == IntPtr.Zero) return;

        IntPtr menu = GetSystemMenu(hwnd, false);
        if (menu == IntPtr.Zero) return;
        // '닫기' 바로 위에 넣는다: … / 구분선 / 정보 / 구분선 / 닫기
        InsertMenu(menu, SC_CLOSE, MF_BYCOMMAND | MF_STRING, AboutCommandId, L.T("WinZstdFirst 정보(&A)"));
        InsertMenu(menu, SC_CLOSE, MF_BYCOMMAND | MF_SEPARATOR, 0, null);

        Win32Properties.AddWndProcHookCallback(window, (IntPtr _, uint msg, IntPtr wParam, IntPtr _, ref bool handled) =>
        {
            if (msg == WM_SYSCOMMAND && ((long)wParam & 0xFFF0) == AboutCommandId)
            {
                handled = true;
                // 창 프로시저 안에서 모달 창을 띄우지 않고, 메시지 처리가 끝난 뒤에 띄운다.
                Dispatcher.UIThread.Post(() =>
                {
                    if (window.IsVisible) _ = new AboutWindow().ShowDialog(window);
                });
            }
            return IntPtr.Zero;
        });
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetSystemMenu(IntPtr hWnd, [MarshalAs(UnmanagedType.Bool)] bool bRevert);

    [DllImport("user32.dll", EntryPoint = "InsertMenuW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InsertMenu(IntPtr hMenu, uint uPosition, uint uFlags, nuint uIDNewItem, string? lpNewItem);
}
