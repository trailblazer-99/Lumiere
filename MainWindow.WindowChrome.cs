using System;
using System.Runtime.InteropServices;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Pages;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Display;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;

namespace LumiereMediaPlayer;

public sealed partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;

        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;

        public POINT ptMaxSize;

        public POINT ptMaxPosition;

        public POINT ptMinTrackSize;

        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;

        public int Top;

        public int Right;

        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;

        public RECT rcMonitor;

        public RECT rcWork;

        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public nint hwnd;

        public nint hwndInsertAfter;

        public int x;

        public int y;

        public int cx;

        public int cy;

        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length;

        public uint flags;

        public uint showCmd;

        public POINT ptMinPosition;

        public POINT ptMaxPosition;

        public RECT rcNormalPosition;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int cxLeftWidth;

        public int cxRightWidth;

        public int cyTopHeight;

        public int cyBottomHeight;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SUBCLASSPROC(nint hWnd, uint uMsg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData);

    private const uint WM_GETMINMAXINFO = 36u;

    private const uint WM_WINDOWPOSCHANGING = 70u;

    private const uint SWP_NOSIZE = 1u;

    private const uint SWP_NOMOVE = 2u;

    private const uint SWP_NOZORDER = 4u;

    private const uint SWP_NOACTIVATE = 16u;

    private const uint SWP_FRAMECHANGED = 32u;

    private const int SW_HIDE = 0;

    private const int SW_SHOWNORMAL = 1;

    private const int SW_SHOW = 5;

    private const int SW_MAXIMIZE = 3;

    private const int WM_SIZE = 5;

    private const nuint SIZE_RESTORED = 0u;

    private const nuint SIZE_MINIMIZED = 1u;

    private const nuint SIZE_MAXIMIZED = 2u;

    private const uint WM_NCDESTROY = 130u;

    private const uint WM_SYSCOMMAND = 274u;

    private const nuint SC_MINIMIZE = 61472u;

    private const uint WM_NCHITTEST = 132u;

    private const uint WM_NCLBUTTONDOWN = 161u;

    private const uint WM_NCLBUTTONUP = 162u;

    private const nuint HTCLIENT = 1u;

    private const nuint HTCAPTION = 2u;

    private const nuint HTSYSMENU = 3u;

    private const nuint HTMINBUTTON = 8u;

    private const nuint HTMAXBUTTON = 9u;

    private const nuint HTCLOSE = 20u;

    private const int SW_MINIMIZE = 6;

    private const uint MONITOR_DEFAULTTONEAREST = 2u;

    private const int WM_SETTINGCHANGE = 26;

    private const int WM_DWMCOLORIZATIONCOLORCHANGED = 800;

    private const uint WM_GETICON = 127u;

    private const uint WM_DPICHANGED = 736u;

    private const uint WM_DISPLAYCHANGE = 126u;

    private const uint WM_POWERBROADCAST = 536u;

    private const nuint PBT_APMPOWERSTATUSCHANGE = 10u;

    private const nuint PBT_POWERSETTINGCHANGE = 32787u;

    private const nuint ICON_SMALL = 0u;

    private const nuint ICON_BIG = 1u;

    private const nuint ICON_SMALL2 = 2u;

    private const int GWL_STYLE = -16;

    private const uint WS_MINIMIZEBOX = 131072u;

    private const uint WS_MAXIMIZEBOX = 65536u;

    private const uint WS_SYSMENU = 524288u;

    private const uint DWMWA_TRANSITIONS_FORCEDISABLED = 3u;

    private const uint DWMWA_USE_IMMERSIVE_DARK_MODE = 20u;

    private const uint DWMWA_WINDOW_CORNER_PREFERENCE = 33u;

    private const uint DWMWA_BORDER_COLOR = 34u;

    private const uint DWMWA_CAPTION_COLOR = 35u;

    private const uint DWMWA_SYSTEMBACKDROP_TYPE = 38u;

    private const uint DWMWA_COLOR_NONE = 4294967294u;

    private const uint DWMWA_COLOR_DEFAULT = 4294967295u;

    private const uint DWMWCP_DEFAULT = 0u;

    private const uint DWMWCP_DONOTROUND = 1u;

    private const uint DWMWCP_ROUND = 2u;

    private const uint DWMSBT_AUTO = 0u;

    private const uint DWMSBT_NONE = 1u;

    private const uint WM_ERASEBKGND = 20u;

    private const int BLACK_BRUSH = 4;

    private const string DesktopChildSiteBridgeClass = "Microsoft.UI.Content.DesktopChildSiteBridge";

    private delegate bool EnumChildProc(nint hwnd, nint lParam);

    private AppWindowPresenterKind _expectedPresenterKind = AppWindowPresenterKind.Overlapped;

    public AppWindowPresenterKind ExpectedPresenterKind => _expectedPresenterKind;

    private SUBCLASSPROC? _subclassProc;

    private nint _subclassHwnd;

    private bool _isPresenterSwitching;

    private bool _isRestoringBounds;

    private bool _wasMaximized;

    private bool _isMinimizing;

    private bool _isFullscreenChromeApplied;

    private bool IsFullscreenPresenterOrExpected =>
        _expectedPresenterKind == AppWindowPresenterKind.FullScreen ||
        AppWindow?.Presenter?.Kind == AppWindowPresenterKind.FullScreen;

    private bool _lockExitBoundsToWorkArea;

    private RECT _exitWorkAreaLockRect;

    private WINDOWPLACEMENT? _savedNormalPlacementForExit;

    private DispatcherTimer? _saveBoundsTimer;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, uint dwAttribute, ref uint pvAttribute, uint cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref MARGINS pMarInset);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(nint hWnd, ref WINDOWPLACEMENT lpwndpl);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPlacement(nint hWnd, [In] ref WINDOWPLACEMENT lpwndpl);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(nint hWnd, SUBCLASSPROC pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern nint DefSubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(nint hWnd, SUBCLASSPROC pfnSubclass, nuint uIdSubclass);

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hWnd, uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint hWnd, uint Msg, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(nint hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(nint hWndParent, EnumChildProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern int FillRect(nint hDC, [In] ref RECT lprc, nint hbr);

    [DllImport("gdi32.dll")]
    private static extern nint GetStockObject(int i);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern nint GetWindowLongPtr64(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(nint hWnd, int nIndex);

    private static nint GetWindowLongPtr(nint hWnd, int nIndex)
    {
        if (IntPtr.Size != 8)
        {
            return GetWindowLong32(hWnd, nIndex);
        }
        return GetWindowLongPtr64(hWnd, nIndex);
    }

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern nint SetWindowLongPtr64(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern int SetWindowLong32(nint hWnd, int nIndex, int dwNewLong);

    private static nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong)
    {
        if (IntPtr.Size != 8)
        {
            return SetWindowLong32(hWnd, nIndex, (int)dwNewLong);
        }
        return SetWindowLongPtr64(hWnd, nIndex, dwNewLong);
    }

    private void SetDwmTransitionsDisabled(bool disabled)
    {
        try
        {
            nint hwnd = _subclassHwnd != IntPtr.Zero ? _subclassHwnd : WindowNative.GetWindowHandle(this);
            if (hwnd != IntPtr.Zero)
            {
                uint pvAttribute = disabled ? 1u : 0u;
                DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref pvAttribute, 4u);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void SetExtendedTitleBarEnabled(bool enabled)
    {
        if (!enabled)
        {
            try
            {
                SetTitleBar(null);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        try
        {
            if (AppWindow?.TitleBar != null)
            {
                if (enabled)
                {
                    if (AppWindow.TitleBar.ExtendsContentIntoTitleBar != true)
                    {
                        AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
                    }
                    if (AppWindow.TitleBar.PreferredHeightOption != TitleBarHeightOption.Tall)
                    {
                        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
                    }
                }
                else
                {
                    // Set PreferredHeightOption while ExtendsContentIntoTitleBar is still true to avoid COMException (0x8007139F).
                    if (AppWindow.TitleBar.ExtendsContentIntoTitleBar &&
                        AppWindow.TitleBar.PreferredHeightOption != TitleBarHeightOption.Collapsed)
                    {
                        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
                    }
                    if (AppWindow.TitleBar.ExtendsContentIntoTitleBar)
                    {
                        AppWindow.TitleBar.ExtendsContentIntoTitleBar = false;
                    }
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        try
        {
            if (ExtendsContentIntoTitleBar != enabled)
            {
                ExtendsContentIntoTitleBar = enabled;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void PrepareExtendedTitleBarForFullscreenEntry()
    {
        SetExtendedTitleBarEnabled(false);
        ApplyFullscreenDwmAttributesOnly(isFullscreen: true);
    }

    private void PrepareExtendedTitleBarForWindowedExit(bool isPipTarget = false)
    {
        SetExtendedTitleBarEnabled(true);
        _ = isPipTarget;
    }

    private void SnapFullscreenDesktopChildSiteBridgeToOrigin(nint hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero ||
                !IsFullscreenPresenterOrExpected ||
                AppWindow?.Presenter?.Kind != AppWindowPresenterKind.FullScreen ||
                !GetClientRect(hwnd, out RECT clientRect))
            {
                return;
            }

            int clientW = clientRect.Right - clientRect.Left;
            int clientH = clientRect.Bottom - clientRect.Top;
            if (clientW <= 0 || clientH <= 0)
            {
                return;
            }

            // WinUI 3 places Microsoft.UI.Content.DesktopChildSiteBridge at Top = 1 when entering
            // FullScreen from an extended title bar, exposing y = 0 of the parent HWND behind XAML.
            var classBuf = new System.Text.StringBuilder(128);
            EnumChildWindows(hwnd, (child, _) =>
            {
                classBuf.Clear();
                if (GetClassName(child, classBuf, classBuf.Capacity) <= 0 ||
                    !string.Equals(classBuf.ToString(), DesktopChildSiteBridgeClass, StringComparison.Ordinal))
                {
                    return true;
                }

                if (!GetWindowRect(child, out RECT childRect))
                {
                    return true;
                }

                POINT topLeft = new() { X = childRect.Left, Y = childRect.Top };
                if (!ScreenToClient(hwnd, ref topLeft))
                {
                    return true;
                }

                int childW = childRect.Right - childRect.Left;
                int childH = childRect.Bottom - childRect.Top;
                if (topLeft.X != 0 || topLeft.Y != 0 || childW != clientW || childH != clientH)
                {
                    SetWindowPos(child, IntPtr.Zero, 0, 0, clientW, clientH, SWP_NOZORDER | SWP_NOACTIVATE);
                }

                return false;
            }, IntPtr.Zero);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void ApplyFullscreenDwmAttributesOnly(bool isFullscreen)
    {
        try
        {
            nint hwnd = _subclassHwnd != IntPtr.Zero ? _subclassHwnd : WindowNative.GetWindowHandle(this);
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            if (isFullscreen)
            {
                uint darkMode = 1u;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, 4u);

                if (Environment.OSVersion.Version.Build >= 22000)
                {
                    uint cornerPref = DWMWCP_DONOTROUND;
                    DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, 4u);

                    uint borderColor = DWMWA_COLOR_NONE;
                    DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, 4u);

                    uint captionColor = 0u;
                    DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref captionColor, 4u);

                    uint backdropType = DWMSBT_NONE;
                    DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdropType, 4u);
                }

                MARGINS zeroMargins = default;
                DwmExtendFrameIntoClientArea(hwnd, ref zeroMargins);
                return;
            }

            if (Environment.OSVersion.Version.Build >= 22000)
            {
                uint cornerPref = DWMWCP_DEFAULT;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, 4u);

                uint borderColor = DWMWA_COLOR_DEFAULT;
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, 4u);

                uint captionColor = DWMWA_COLOR_DEFAULT;
                DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref captionColor, 4u);

                uint backdropType = DWMSBT_AUTO;
                DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdropType, 4u);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void ApplyFullscreenWindowChromeState(bool isFullscreen, bool forceRefresh = false, bool isPipTarget = false)
    {
        try
        {
            nint hwnd = _subclassHwnd != IntPtr.Zero ? _subclassHwnd : WindowNative.GetWindowHandle(this);
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            if (isFullscreen)
            {
                if (!IsFullscreenPresenterOrExpected)
                {
                    return;
                }

                bool isActualFullscreenPresenter = AppWindow?.Presenter?.Kind == AppWindowPresenterKind.FullScreen;
                bool needsTitleBarSuppression = isActualFullscreenPresenter &&
                    (ExtendsContentIntoTitleBar || (AppWindow?.TitleBar?.ExtendsContentIntoTitleBar ?? false));

                if (!forceRefresh && _isFullscreenChromeApplied && !needsTitleBarSuppression)
                {
                    if (isActualFullscreenPresenter)
                    {
                        SnapFullscreenDesktopChildSiteBridgeToOrigin(hwnd);
                    }
                    return;
                }

                ApplyFullscreenDwmAttributesOnly(isFullscreen: true);
                LumenDesktopBackdropService.Instance.SetPaused(true);

                if (isActualFullscreenPresenter)
                {
                    SetExtendedTitleBarEnabled(false);

                    // Re-apply after disabling the extended title bar in case WinUI resets DWM frame margins or border color.
                    ApplyFullscreenDwmAttributesOnly(isFullscreen: true);
                    SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                    SnapFullscreenDesktopChildSiteBridgeToOrigin(hwnd);
                    _isFullscreenChromeApplied = true;
                }
                else if (forceRefresh)
                {
                    SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                }

                return;
            }

            bool needsTitleBarRestore = !ExtendsContentIntoTitleBar ||
                (AppWindow?.TitleBar != null && !AppWindow.TitleBar.ExtendsContentIntoTitleBar);

            if (!forceRefresh && !_isFullscreenChromeApplied && !needsTitleBarRestore)
            {
                return;
            }

            _isFullscreenChromeApplied = false;
            PrepareExtendedTitleBarForWindowedExit(isPipTarget);
            ApplyFullscreenDwmAttributesOnly(isFullscreen: false);
            UpdateWindowFrameTheme(ThemeHelper.GetEffectiveElementTheme());

            if (!isPipTarget)
            {
                ApplyTitleBarDragRegion();
                UpdateTitleBarInsets();
            }

            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void BeginMaximizedExitOverlappedLock()
    {
        _lockExitBoundsToWorkArea = false;
        _savedNormalPlacementForExit = null;
        try
        {
            nint hwnd = _subclassHwnd != IntPtr.Zero ? _subclassHwnd : WindowNative.GetWindowHandle(this);
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            nint monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero)
            {
                return;
            }

            MONITORINFO mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(monitor, ref mi))
            {
                return;
            }

            WINDOWPLACEMENT wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            if (GetWindowPlacement(hwnd, ref wp))
            {
                int normalW = wp.rcNormalPosition.Right - wp.rcNormalPosition.Left;
                int normalH = wp.rcNormalPosition.Bottom - wp.rcNormalPosition.Top;
                int workW = mi.rcWork.Right - mi.rcWork.Left;
                int workH = mi.rcWork.Bottom - mi.rcWork.Top;
                if (normalW >= 320 && normalH >= 200 && (normalW < workW - 8 || normalH < workH - 8))
                {
                    _savedNormalPlacementForExit = wp;
                }
            }

            _exitWorkAreaLockRect = mi.rcWork;
            _lockExitBoundsToWorkArea = true;
        }
        catch
        {
            _lockExitBoundsToWorkArea = false;
        }
    }

    private void EndMaximizedExitOverlappedLock()
    {
        _lockExitBoundsToWorkArea = false;
    }

    private void RestoreSavedNormalPlacementIfClobbered()
    {
        if (!_savedNormalPlacementForExit.HasValue)
        {
            return;
        }

        WINDOWPLACEMENT saved = _savedNormalPlacementForExit.Value;
        _savedNormalPlacementForExit = null;
        try
        {
            nint hwnd = _subclassHwnd != IntPtr.Zero ? _subclassHwnd : WindowNative.GetWindowHandle(this);
            if (hwnd == IntPtr.Zero || !IsZoomed(hwnd))
            {
                return;
            }

            WINDOWPLACEMENT current = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            if (!GetWindowPlacement(hwnd, ref current))
            {
                return;
            }

            int workW = _exitWorkAreaLockRect.Right - _exitWorkAreaLockRect.Left;
            int workH = _exitWorkAreaLockRect.Bottom - _exitWorkAreaLockRect.Top;
            int curNormalW = current.rcNormalPosition.Right - current.rcNormalPosition.Left;
            int curNormalH = current.rcNormalPosition.Bottom - current.rcNormalPosition.Top;
            if (workW > 0 && workH > 0 && curNormalW >= workW - 12 && curNormalH >= workH - 12)
            {
                saved.showCmd = SW_MAXIMIZE;
                SetWindowPlacement(hwnd, ref saved);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private bool SafeSetPresenter(AppWindowPresenterKind kind)
    {
        _isPresenterSwitching = true;
        try
        {
            if (AppWindow == null)
            {
                return false;
            }
            if (kind == AppWindowPresenterKind.FullScreen)
            {
                _expectedPresenterKind = AppWindowPresenterKind.FullScreen;
                PrepareExtendedTitleBarForFullscreenEntry();
            }
            AppWindow.SetPresenter(kind);
            _expectedPresenterKind = kind;
            return true;
        }
        catch (Exception)
        {
            _expectedPresenterKind = AppWindow?.Presenter?.Kind ?? AppWindowPresenterKind.Overlapped;
            return false;
        }
        finally
        {
            _isPresenterSwitching = false;
        }
    }

    private void InitializeSubclassing()
    {
        try
        {
            nint windowHandle = WindowNative.GetWindowHandle(this);
            if (windowHandle != IntPtr.Zero)
            {
                _subclassHwnd = windowHandle;
                _subclassProc = SubclassWndProc;
                SetWindowSubclass(windowHandle, _subclassProc, 1001u, 0u);
            }
        }
        catch (Exception)
        {
        }
    }

    private nint SubclassWndProc(nint hWnd, uint uMsg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData)
    {
        if (uMsg == WM_WINDOWPOSCHANGING && _lockExitBoundsToWorkArea && lParam != IntPtr.Zero)
        {
            try
            {
                WINDOWPOS wp = Marshal.PtrToStructure<WINDOWPOS>(lParam);
                int workW = _exitWorkAreaLockRect.Right - _exitWorkAreaLockRect.Left;
                int workH = _exitWorkAreaLockRect.Bottom - _exitWorkAreaLockRect.Top;
                if (workW > 100 && workH > 100 &&
                    (wp.flags & SWP_NOSIZE) == 0 &&
                    (wp.cx < workW || wp.cy < workH))
                {
                    wp.x = _exitWorkAreaLockRect.Left;
                    wp.y = _exitWorkAreaLockRect.Top;
                    wp.cx = workW;
                    wp.cy = workH;
                    wp.flags &= ~SWP_NOMOVE;
                    Marshal.StructureToPtr(wp, lParam, fDeleteOld: false);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        if (_isPresenterSwitching)
        {
            return DefSubclassProc(hWnd, uMsg, wParam, lParam);
        }
        try
        {
            switch (uMsg)
            {
                case 130u:
                    {
                        nint result = DefSubclassProc(hWnd, uMsg, wParam, lParam);
                        try
                        {
                            if (_subclassProc != null)
                            {
                                RemoveWindowSubclass(hWnd, _subclassProc, uIdSubclass);
                            }
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        _subclassHwnd = IntPtr.Zero;
                        return result;
                    }
                case 127u:
                    switch ((long)(nint)wParam)
                    {
                        case 1L:
                            {
                                nint currentBigHIcon = AppIconHelper.CurrentBigHIcon;
                                if (currentBigHIcon != IntPtr.Zero)
                                {
                                    return currentBigHIcon;
                                }
                                break;
                            }
                        case 0L:
                        case 2L:
                            {
                                nint currentSmallHIcon = AppIconHelper.CurrentSmallHIcon;
                                if (currentSmallHIcon != IntPtr.Zero)
                                {
                                    return currentSmallHIcon;
                                }
                                break;
                            }
                    }
                    break;
                case 132u:
                    {
                        nint num = DefSubclassProc(hWnd, uMsg, wParam, lParam);
                        if (num == 8 || num == 9 || num == 20)
                        {
                            return num;
                        }
                        AppWindow appWindow = AppWindow;
                        bool num2 = (((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen) || _expectedPresenterKind == AppWindowPresenterKind.FullScreen) && _expectedPresenterKind != AppWindowPresenterKind.Overlapped;
                        AppWindow appWindow2 = AppWindow;
                        bool flag = (object)appWindow2 != null && appWindow2.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay;
                        if (num2 | flag)
                        {
                            return num;
                        }
                        short num3 = (short)(((IntPtr)lParam).ToInt64() & 0xFFFF);
                        short num4 = (short)((((IntPtr)lParam).ToInt64() >> 16) & 0xFFFF);
                        bool flag2 = IsZoomed(hWnd) || (AppWindow?.Presenter is OverlappedPresenter overlappedPresenter2 && overlappedPresenter2.State == OverlappedPresenterState.Maximized);
                        uint dpiForWindow = GetDpiForWindow(hWnd);
                        float num5 = ((dpiForWindow != 0) ? ((float)dpiForWindow / 96f) : 1f);
                        int num6 = (int)Math.Round(48.0 * (double)num5);
                        int num7 = 0;
                        try
                        {
                            num7 = ((AppWindow?.TitleBar != null) ? AppWindow.TitleBar.RightInset : 0);
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        if (num7 <= 0)
                        {
                            num7 = (int)Math.Round(140.0 * (double)num5);
                        }
                        int num9;
                        int num10;
                        if (flag2)
                        {
                            MONITORINFO lpmi = new MONITORINFO
                            {
                                cbSize = Marshal.SizeOf<MONITORINFO>()
                            };
                            nint num8 = MonitorFromWindow(hWnd, 2u);
                            if (num8 != IntPtr.Zero && GetMonitorInfo(num8, ref lpmi))
                            {
                                num9 = lpmi.rcWork.Right;
                                num10 = lpmi.rcWork.Top;
                            }
                            else
                            {
                                GetWindowRect(hWnd, out var lpRect);
                                int num11 = (int)Math.Round(8.0 * (double)num5);
                                num9 = lpRect.Right - num11;
                                num10 = lpRect.Top + num11;
                            }
                            if (num4 < num10)
                            {
                                num4 = (short)num10;
                            }
                            if (num3 > num9)
                            {
                                num3 = (short)num9;
                            }
                        }
                        else
                        {
                            GetWindowRect(hWnd, out var lpRect2);
                            num9 = lpRect2.Right;
                            num10 = lpRect2.Top;
                        }
                        int num12 = num10 + num6;
                        int num13 = num9 - num7;
                        if (num4 >= num10 && num4 < num12 && num3 >= num13 && num3 <= num9)
                        {
                            int num14 = num7 / 3;
                            if (num14 > 0)
                            {
                                int num15 = num13 + num14;
                                int num16 = num13 + 2 * num14;
                                if (num3 < num15)
                                {
                                    return 8;
                                }
                                if (num3 < num16)
                                {
                                    return 9;
                                }
                                return 20;
                            }
                        }
                        return num;
                    }
                case 161u:
                    if (wParam == 8)
                    {
                        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
                    }
                    break;
                case 162u:
                    if (wParam != 8)
                    {
                        break;
                    }
                    if (AppWindow?.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Minimized } overlappedPresenter)
                    {
                        _isMinimizing = true;
                        try
                        {
                            overlappedPresenter.Minimize();
                            return 0;
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        finally
                        {
                            _isMinimizing = false;
                        }
                    }
                    return DefSubclassProc(hWnd, uMsg, wParam, lParam);
                case 274u:
                    if ((wParam & 0xFFF0) != 61472)
                    {
                        break;
                    }
                    if (!_isMinimizing && AppWindow?.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Minimized } overlappedPresenter3)
                    {
                        _isMinimizing = true;
                        try
                        {
                            overlappedPresenter3.Minimize();
                            return 0;
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        finally
                        {
                            _isMinimizing = false;
                        }
                    }
                    return DefSubclassProc(hWnd, uMsg, wParam, lParam);
                case 36u:
                    {
                        nint result2 = DefSubclassProc(hWnd, uMsg, wParam, lParam);
                        if (lParam != IntPtr.Zero && !IsIconic(hWnd))
                        {
                            try
                            {
                                MINMAXINFO structure = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                                uint dpiForWindow2 = GetDpiForWindow(hWnd);
                                float num17 = ((dpiForWindow2 != 0) ? ((float)dpiForWindow2 / 96f) : 1f);
                                AppWindow appWindow3 = AppWindow;
                                int num18;
                                int num19;
                                if ((object)appWindow3 == null)
                                {
                                    num18 = 0;
                                }
                                else
                                {
                                    num18 = ((appWindow3.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay) ? 1 : 0);
                                    if (num18 != 0)
                                    {
                                        num19 = 240;
                                        goto IL_0518;
                                    }
                                }
                                num19 = 320;
                                goto IL_0518;
                            IL_0518:
                                int num20 = (int)((float)num19 * num17);
                                int num21 = (int)((float)((num18 != 0) ? 160 : 200) * num17);
                                if (structure.ptMinTrackSize.X < num20)
                                {
                                    structure.ptMinTrackSize.X = num20;
                                }
                                if (structure.ptMinTrackSize.Y < num21)
                                {
                                    structure.ptMinTrackSize.Y = num21;
                                }
                                Marshal.StructureToPtr(structure, lParam, fDeleteOld: false);
                            }
                            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        }
                        return result2;
                    }
                case 736u:
                    DispatcherQueue?.TryEnqueue(() =>
                    {
                        UpdateTitleBarInsets();
                        AppIconHelper.UpdateAppIcon(this);
                        try
                        {
                            (AppServices.DisplayManager as Services.Display.AdvancedColorDisplayManager)?.NotifyWindowMonitorOrDpiChanged(forceRefresh: true);
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        NotifyLumenDesktopBoundsChanged();
                    });
                    break;
                case 126u: // WM_DISPLAYCHANGE
                    DispatcherQueue?.TryEnqueue(() =>
                    {
                        try
                        {
                            (AppServices.DisplayManager as Services.Display.AdvancedColorDisplayManager)?.NotifyWindowMonitorOrDpiChanged(forceRefresh: true);
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        LumenDesktopBackdropService.Instance.NotifyWallpaperChanged();
                        NotifyLumenDesktopBoundsChanged(forceReinit: true);
                    });
                    break;
                case 536u: // WM_POWERBROADCAST
                    if (wParam == PBT_APMPOWERSTATUSCHANGE || wParam == PBT_POWERSETTINGCHANGE)
                    {
                        DispatcherQueue?.TryEnqueue(() =>
                        {
                            try
                            {
                                (AppServices.DisplayManager as Services.Display.AdvancedColorDisplayManager)?.NotifyWindowMonitorOrDpiChanged(forceRefresh: true);
                            }
                            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        });
                    }
                    break;
                case 26u:
                case 800u:
                    if (uMsg == 26u)
                    {
                        bool isWallpaperChange = wParam == 0x0014u;
                        if (!isWallpaperChange && lParam != IntPtr.Zero)
                        {
                            try
                            {
                                string? settingName = Marshal.PtrToStringUni(lParam);
                                isWallpaperChange = string.Equals(settingName, "WallPaper", StringComparison.OrdinalIgnoreCase);
                            }
                            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                        }
                        if (isWallpaperChange)
                        {
                            DispatcherQueue?.TryEnqueue(() => LumenDesktopBackdropService.Instance.NotifyWallpaperChanged());
                        }
                    }
                    if (AppServices.Settings.Current.AccentColor == AccentColorOption.SystemDefault)
                    {
                        DispatcherQueue?.TryEnqueue(() =>
                        {
                            ThemeHelper.InvalidateSystemAccentCache();
                            ThemeHelper.ApplyAccentColor(AccentColorOption.SystemDefault);
                            AppIconHelper.UpdateAppIcon(this);
                        });
                    }
                    break;
                case 6u: // WM_ACTIVATE: check Slideshow / Spotlight wallpaper updates cleanly with zero polling
                    if ((wParam & 0xFFFFu) != 0)
                    {
                        DispatcherQueue?.TryEnqueue(() => LumenDesktopBackdropService.Instance.RefreshWallpaperIfChanged());
                    }
                    break;
                case WM_ERASEBKGND:
                    if (IsFullscreenPresenterOrExpected && wParam != 0 && GetClientRect(hWnd, out RECT eraseRect))
                    {
                        nint blackBrush = GetStockObject(BLACK_BRUSH);
                        if (blackBrush != IntPtr.Zero)
                        {
                            FillRect((nint)wParam, ref eraseRect, blackBrush);
                            return 1;
                        }
                    }
                    break;
                case 5u:
                    {
                        switch ((long)(nint)wParam)
                        {
                            case 1L:
                                _isMinimizing = false;
                                try
                                {
                                    AppServices.HdrPipeline.SetSuspended(isSuspended: true);
                                }
                                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                                goto end_IL_001a;
                            case 2L:
                                _wasMaximized = true;
                                _isMinimizing = false;
                                try
                                {
                                    AppServices.HdrPipeline.SetSuspended(isSuspended: false);
                                }
                                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                                goto end_IL_001a;
                            case 0L:
                                if (_wasMaximized && !_isRestoringBounds && !_isClosingAnimated && !_isFullscreenTransitioning && !_isPresenterSwitching)
                                {
                                    _wasMaximized = false;
                                    _isMinimizing = false;
                                    try
                                    {
                                        AppServices.HdrPipeline.SetSuspended(isSuspended: false);
                                    }
                                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                                    if (Environment.OSVersion.Version.Build >= 22000)
                                    {
                                        uint pvAttribute = IsFullscreenPresenterOrExpected ? DWMWCP_DONOTROUND : DWMWCP_DEFAULT;
                                        DwmSetWindowAttribute(hWnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pvAttribute, 4u);
                                        if (IsFullscreenPresenterOrExpected)
                                        {
                                            uint borderColor = DWMWA_COLOR_NONE;
                                            DwmSetWindowAttribute(hWnd, DWMWA_BORDER_COLOR, ref borderColor, 4u);
                                            uint captionColor = 0u;
                                            DwmSetWindowAttribute(hWnd, DWMWA_CAPTION_COLOR, ref captionColor, 4u);
                                        }
                                    }
                                    goto end_IL_001a;
                                }
                                break;
                        }
                        if (wParam == 0)
                        {
                            try
                            {
                                AppServices.HdrPipeline.SetSuspended(isSuspended: false);
                            }
                            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                            if (IsFullscreenPresenterOrExpected)
                            {
                                SnapFullscreenDesktopChildSiteBridgeToOrigin(hWnd);
                            }
                        }
                        break;
                    }
                end_IL_001a:
                    break;
            }
        }
        catch (Exception)
        {
        }
        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private void OnWindowActivated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs args)
    {
        if (_subclassHwnd != IntPtr.Zero && IsIconic(_subclassHwnd))
        {
            return;
        }
        if (AppTitleBar != null)
        {
            AppTitleBar.Opacity = ((args.WindowActivationState == WindowActivationState.Deactivated) ? 0.5 : 1.0);
        }
        LumenUiBackdropService.Instance.NotifyEnvironmentChanged(
            recapture: args.WindowActivationState != WindowActivationState.Deactivated);
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            return;
        }
        try
        {
            AppIconHelper.RefreshTaskbarIcon(this);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            AppleTvLifecycleService.Instance.CheckAndCleanupIfClosed();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        if (AppServices.Settings.Current.AccentColor == AccentColorOption.SystemDefault)
        {
            ThemeHelper.AccentPalette accentPalette = ThemeHelper.GetAccentPalette(AccentColorOption.SystemDefault);
            ThemeHelper.InvalidateSystemAccentCache();
            ThemeHelper.AccentPalette accentPalette2 = ThemeHelper.GetAccentPalette(AccentColorOption.SystemDefault);
            if (accentPalette != accentPalette2)
            {
                ThemeHelper.ApplyAccentColor(AccentColorOption.SystemDefault);
            }
        }
    }

    private void SaveAndClearRowDefinitions()
    {
        if (RootGrid != null && RootGrid.RowDefinitions.Count > 1)
        {
            RootGrid.RowDefinitions[0].Height = new GridLength(1.0, GridUnitType.Star);
            RootGrid.RowDefinitions[1].Height = new GridLength(0.0, GridUnitType.Pixel);
        }
    }

    private void RestoreRowDefinitions()
    {
        if (RootGrid != null && RootGrid.RowDefinitions.Count > 1)
        {
            RootGrid.RowDefinitions[0].Height = new GridLength(1.0, GridUnitType.Star);
            RootGrid.RowDefinitions[1].Height = GridLength.Auto;
        }
    }

    private void ConfigureWindow()
    {
        string appTitle = Services.UpdateService.GetAppDisplayTitle();
        Title = appTitle;
        Visibility betaBadgeVisibility = Services.UpdateService.IsBetaBuild ? Visibility.Visible : Visibility.Collapsed;
        if (PaneBetaBadge != null) PaneBetaBadge.Visibility = betaBadgeVisibility;
        if (CenteredBetaBadge != null) CenteredBetaBadge.Visibility = betaBadgeVisibility;
        ExtendsContentIntoTitleBar = true;
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            AppWindowTitleBar titleBar = AppWindow.TitleBar;
            titleBar.ExtendsContentIntoTitleBar = true;
            titleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
            titleBar.BackgroundColor = Colors.Transparent;
            titleBar.InactiveBackgroundColor = Colors.Transparent;
            titleBar.ButtonBackgroundColor = Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        }
        ApplyTitleBarDragRegion();
        StartupProfiler.Mark("Cfg.TitleBar");
        try
        {
            ElementSoundPlayer.State = ((!AppServices.Settings.Current.EnableSoundEffects) ? ElementSoundPlayerState.Off : ElementSoundPlayerState.On);
            ElementSoundPlayer.SpatialAudioMode = ElementSpatialAudioMode.Auto;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            nint windowHandle = WindowNative.GetWindowHandle(this);
            if (windowHandle != IntPtr.Zero)
            {
                uint pvAttribute = 0u;
                DwmSetWindowAttribute(windowHandle, 33u, ref pvAttribute, 4u);
                nint windowLongPtr = GetWindowLongPtr(windowHandle, -16);
                nint num = 720896;
                if ((windowLongPtr & num) != num)
                {
                    SetWindowLongPtr(windowHandle, -16, windowLongPtr | num);
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        InitializeSubclassing();
        StartupProfiler.Mark("Cfg.Subclass");
        Activated += OnWindowActivated;
        try
        {
            if (TitleBarBrandIcon != null)
            {
                AppIconHelper.RegisterBrandIcon(TitleBarBrandIcon);
            }
            if (CenteredBrandIcon != null)
            {
                AppIconHelper.RegisterBrandIcon(CenteredBrandIcon);
            }
            AppIconHelper.UpdateAppIcon(this);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        StartupProfiler.Mark("Cfg.AppIcon");
        if (AppWindow?.Presenter is OverlappedPresenter overlappedPresenter)
        {
            overlappedPresenter.IsResizable = true;
            overlappedPresenter.IsMaximizable = true;
            overlappedPresenter.IsMinimizable = true;
        }
        RestoreWindowBounds();
        StartupProfiler.Mark("Cfg.Bounds");
        if (!(AppWindow == null))
        {
            AppWindow.Closing += OnWindowClosing;
            AppWindow.Changed += OnAppWindowChanged;
            Closed += OnWindowClosed;
        }
    }

    private System.Threading.CancellationTokenSource? _minimizedDeepTrimCts;
    private bool _isWindowMinimizedForDiagnostics;

    private void ScheduleMinimizedDeepTrim()
    {
        CancelMinimizedDeepTrim();
        var cts = new System.Threading.CancellationTokenSource();
        _minimizedDeepTrimCts = cts;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(60), cts.Token).ConfigureAwait(false);
                if (!cts.IsCancellationRequested && !_isCloseFinalized && !_isClosingAnimated && !_isCleanedUp)
                {
                    MemoryTrimHelper.Trim(MemoryTrimTier.Deep);
                }
            }
            catch (OperationCanceledException)
            {
                // Window restored before sustained idle window elapsed
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        });
    }

    private void CancelMinimizedDeepTrim()
    {
        var cts = System.Threading.Interlocked.Exchange(ref _minimizedDeepTrimCts, null);
        if (cts != null)
        {
            try { cts.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            cts.Dispose();
        }
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        try
        {
            OverlappedPresenter obj = sender.Presenter as OverlappedPresenter;
            bool flag = ((object)obj != null && obj.State == OverlappedPresenterState.Minimized) || (_subclassHwnd != IntPtr.Zero && IsIconic(_subclassHwnd));
            try
            {
                AppServices.HdrPipeline.SetSuspended(flag);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            if ((flag || (args.DidVisibilityChange && !sender.IsVisible)) &&
                !_isCloseFinalized && !_isClosingAnimated && !_isCleanedUp)
            {
                if (!_isWindowMinimizedForDiagnostics)
                {
                    _isWindowMinimizedForDiagnostics = true;
                    if (App.Services != null)
                    {
                        AppServices.MemoryDiagnostics.SetMinimized(true);
                        AppServices.MemoryDiagnostics.CaptureSnapshotAsync("Minimized", includeChildProcesses: true);
                    }
                    MemoryTrimHelper.TrimAsync(MemoryTrimTier.Normal, delayMs: 150);
                    ScheduleMinimizedDeepTrim();
                }
                if (AppServices.Settings.Current.EnableAppLock && AppServices.Settings.Current.AppLockWhenMinimized)
                {
                    _isMinimizedForLock = true;
                    if (!_isLocked)
                    {
                        LockApp(autoPrompt: false);
                    }
                }
            }
            else if (_isMinimizedForLock)
            {
                CancelMinimizedDeepTrim();
                if (_isWindowMinimizedForDiagnostics)
                {
                    _isWindowMinimizedForDiagnostics = false;
                    AppServices.MemoryDiagnostics.SetMinimized(false);
                }
                _isMinimizedForLock = false;
                if (AppServices.Settings.Current.EnableAppLock && AppServices.Settings.Current.AppLockWhenMinimized)
                {
                    if (!_isLocked)
                    {
                        LockApp(autoPrompt: true);
                    }
                    else
                    {
                        DispatcherQueue?.TryEnqueue(() => _ = RequestAppUnlockAsync());
                    }
                }
            }
            if (flag)
            {
                _saveBoundsTimer?.Stop();
                LumenDesktopBackdropService.Instance.SetPaused(true);
                return;
            }
            CancelMinimizedDeepTrim();
            if (_isWindowMinimizedForDiagnostics)
            {
                _isWindowMinimizedForDiagnostics = false;
                if (App.Services != null)
                {
                    AppServices.MemoryDiagnostics.SetMinimized(false);
                }
            }
            LumenDesktopBackdropService.Instance.SetPaused(false);
            if (args.DidSizeChange || args.DidPositionChange)
            {
                NotifyLumenDesktopBoundsChanged();
                if (args.DidSizeChange)
                {
                    LumenUiBackdropService.Instance.NotifyInteractionMoving(ContentFrameHost);
                }
                LumenUiBackdropService.Instance.NotifyEnvironmentChanged(recapture: false);
                if (args.DidPositionChange)
                {
                    try
                    {
                        (AppServices.DisplayManager as Services.Display.AdvancedColorDisplayManager)?.NotifyWindowMonitorOrDpiChanged(forceRefresh: false);
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
                try
                {
                    UpdateTitleBarInsets();
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                if (!_isRestoringBounds && !_isClosingAnimated)
                {
                    if (_saveBoundsTimer == null)
                    {
                        _saveBoundsTimer = new DispatcherTimer
                        {
                            Interval = TimeSpan.FromMilliseconds(500L)
                        };
                        _saveBoundsTimer.Tick += (object? s, object e) =>
                        {
                            _saveBoundsTimer?.Stop();
                            if (!_isRestoringBounds && !_isClosingAnimated)
                            {
                                SaveWindowBounds();
                            }
                        };
                    }
                    _saveBoundsTimer?.Stop();
                    _saveBoundsTimer?.Start();
                }
            }
            if (!args.DidPresenterChange)
            {
                return;
            }
            LumenUiBackdropService.Instance.NotifyEnvironmentChanged(recapture: true);
            try
            {
                UpdateTitleBarInsets();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _lastPresenterChangeTime = DateTime.UtcNow;
            bool isPip = (object)sender != null && sender.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay;
            if (!_isPipTransitioning && !_isFullscreenTransitioning && isPip != _wasInPipMode)
            {
                DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
                {
                    try
                    {
                        TransportControls.IsInPipMode = isPip;
                        UpdateLayoutForPip(isPip);
                    }
                    catch (Exception)
                    {
                    }
                });
            }
            bool flag2 = (object)sender != null && sender.Presenter?.Kind == AppWindowPresenterKind.FullScreen;
            RefreshFullscreenStateCaches();
            if (!_isPresenterSwitching && flag2 && (args.DidSizeChange || args.DidPresenterChange))
            {
                if (args.DidPresenterChange)
                {
                    ApplyFullscreenWindowChromeState(isFullscreen: true, forceRefresh: true);
                }
                else
                {
                    SnapFullscreenDesktopChildSiteBridgeToOrigin(_subclassHwnd != IntPtr.Zero ? _subclassHwnd : WindowNative.GetWindowHandle(this));
                }
            }
            try
            {
                AppServices.HdrPipeline.SetFullscreenState(flag2);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            if (!flag2)
            {
                try
                {
                    SetCursorVisibility(visible: true);
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            if (isPip)
            {
                _expectedPresenterKind = AppWindowPresenterKind.CompactOverlay;
                return;
            }
            AppWindowPresenterKind? appWindowPresenterKind = sender?.Presenter?.Kind;
            if (!appWindowPresenterKind.HasValue)
            {
                return;
            }
            AppWindowPresenterKind valueOrDefault = appWindowPresenterKind.GetValueOrDefault();
            if (valueOrDefault == _expectedPresenterKind || _isFullscreenTransitioning || _wasInPipMode)
            {
                _expectedPresenterKind = valueOrDefault;
            }
            else if (flag2)
            {
                if (_expectedPresenterKind == AppWindowPresenterKind.Overlapped && Environment.TickCount64 - _lastFullscreenTransitionTicks < 600)
                {
                    return;
                }
                _expectedPresenterKind = AppWindowPresenterKind.FullScreen;
                DispatcherQueue.SafeEnqueueAsync(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, async () =>
                {
                    try
                    {
                        await EnterFullscreenAnimatedAsync();
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }, "OnAppWindowChanged", "V:\\Projects\\Lumiere\\MainWindow.xaml.cs", 1575);
            }
            else if (_expectedPresenterKind == AppWindowPresenterKind.FullScreen)
            {
                _expectedPresenterKind = valueOrDefault;
                DispatcherQueue.SafeEnqueueAsync(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, async () =>
                {
                    try
                    {
                        await ExitFullscreenAnimatedAsync();
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }, "OnAppWindowChanged", "V:\\Projects\\Lumiere\\MainWindow.xaml.cs", 1583);
            }
            else
            {
                _expectedPresenterKind = valueOrDefault;
            }
        }
        catch (Exception)
        {
        }
    }

    private Microsoft.UI.Xaml.Media.Animation.Storyboard? _accessibleSoundCueStoryboard;
    private System.Threading.CancellationTokenSource? _accessibleSoundCueCts;

    public void TriggerAccessibleVisualSoundCue(
        string? label = null,
        Helpers.SoundCueKind kind = Helpers.SoundCueKind.Info)
    {
        try
        {
            if (AccessibleSoundCueBanner == null)
            {
                return;
            }

            _accessibleSoundCueCts?.Cancel();
            _accessibleSoundCueCts?.Dispose();
            var cts = new System.Threading.CancellationTokenSource();
            _accessibleSoundCueCts = cts;

            _accessibleSoundCueStoryboard?.Stop();
            _accessibleSoundCueStoryboard = null;

            Microsoft.UI.Xaml.Media.Brush cueBrush = kind switch
            {
                Helpers.SoundCueKind.Error => new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 213, 94, 0)),
                Helpers.SoundCueKind.Muted => new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 224, 159, 62)),
                Helpers.SoundCueKind.SleepTimer => new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 138, 107, 255)),
                _ => Helpers.ThemeResourceHelper.TryGetThemeBrush("AccentFillColorDefaultBrush", out var themeAccentBrush) && themeAccentBrush != null
                    ? themeAccentBrush
                    : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 0, 120, 212))
            };

            if (AccessibleSoundCueBar != null)
            {
                AccessibleSoundCueBar.Background = cueBrush;
            }

            if (AccessibleSoundCuePill != null && AccessibleSoundCueText != null && AccessibleSoundCueIcon != null)
            {
                if (!string.IsNullOrWhiteSpace(label))
                {
                    AccessibleSoundCueText.Text = label;
                    AccessibleSoundCueIcon.Glyph = kind switch
                    {
                        Helpers.SoundCueKind.Error => "\uE783",
                        Helpers.SoundCueKind.Muted => "\uE74F",
                        Helpers.SoundCueKind.Playback => "\uE768",
                        Helpers.SoundCueKind.SleepTimer => "\uE823",
                        _ => "\uE767"
                    };
                    AccessibleSoundCuePill.BorderBrush = cueBrush;
                    AccessibleSoundCueIcon.Foreground = cueBrush;
                    AccessibleSoundCuePill.Visibility = Visibility.Visible;
                }
                else
                {
                    AccessibleSoundCuePill.Visibility = Visibility.Collapsed;
                }
            }

            AccessibleSoundCueBanner.Visibility = Visibility.Visible;

            if (!Helpers.ThemeHelper.IsAnimationEnabled)
            {
                AccessibleSoundCueBanner.Opacity = 0.96;
                _ = DismissAccessibleVisualSoundCueAfterDelayAsync(
                    string.IsNullOrWhiteSpace(label) ? 500 : 1200,
                    cts.Token);
                return;
            }

            var holdEndMs = string.IsNullOrWhiteSpace(label) ? 450 : 1200;
            var fadeEndMs = holdEndMs + 220;

            var anim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames();
            anim.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame
            {
                KeyTime = Microsoft.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0)),
                Value = 0.0
            });
            anim.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame
            {
                KeyTime = Microsoft.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90)),
                Value = 0.98
            });
            anim.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame
            {
                KeyTime = Microsoft.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(holdEndMs)),
                Value = 0.98
            });
            anim.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame
            {
                KeyTime = Microsoft.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(fadeEndMs)),
                Value = 0.0
            });

            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, AccessibleSoundCueBanner);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, nameof(UIElement.Opacity));

            var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
            sb.Children.Add(anim);
            sb.Completed += (_, _) =>
            {
                if (!cts.IsCancellationRequested && AccessibleSoundCueBanner != null)
                {
                    AccessibleSoundCueBanner.Opacity = 0.0;
                    AccessibleSoundCueBanner.Visibility = Visibility.Collapsed;
                }
            };
            _accessibleSoundCueStoryboard = sb;
            sb.Begin();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async System.Threading.Tasks.Task DismissAccessibleVisualSoundCueAfterDelayAsync(
        int delayMs,
        System.Threading.CancellationToken cancellationToken)
    {
        try
        {
            await System.Threading.Tasks.Task.Delay(delayMs, cancellationToken);
            if (!cancellationToken.IsCancellationRequested && AccessibleSoundCueBanner != null)
            {
                AccessibleSoundCueBanner.Opacity = 0.0;
                AccessibleSoundCueBanner.Visibility = Visibility.Collapsed;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }
}
