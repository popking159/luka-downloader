using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace LukaDownloader.App.Services;

public sealed class ClipboardMonitorService : IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    private HwndSource? _source;
    private IntPtr _hwnd;
    private string _lastUrl = string.Empty;

    public Func<bool>? IsEnabled { get; set; }
    public Func<IReadOnlyList<string>>? GetExtensions { get; set; }
    public event Action<string>? UrlDetected;

    public void Attach(Window window)
    {
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
        AddClipboardFormatListener(_hwnd);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE && (IsEnabled?.Invoke() ?? false))
        {
            TryReadClipboard();
        }
        return IntPtr.Zero;
    }

    private void TryReadClipboard()
    {
        try
        {
            if (!System.Windows.Clipboard.ContainsText()) return;
            var text = System.Windows.Clipboard.GetText()?.Trim();
            if (string.IsNullOrWhiteSpace(text) || text.Length > 2048 || text.Contains('\n')) return;
            if (string.Equals(text, _lastUrl, StringComparison.Ordinal)) return;

            if (text.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            {
                _lastUrl = text;
                UrlDetected?.Invoke(text);
                return;
            }

            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return;
            if (uri.Scheme is not ("http" or "https" or "ftp" or "ftps")) return;

            var ext = System.IO.Path.GetExtension(uri.AbsolutePath);
            var allowed = GetExtensions?.Invoke() ?? [];
            if (!string.IsNullOrWhiteSpace(ext) && allowed.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase)))
            {
                _lastUrl = text;
                UrlDetected?.Invoke(text);
            }
        }
        catch
        {
            // Clipboard may be locked momentarily by another process
        }
    }

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero)
        {
            RemoveClipboardFormatListener(_hwnd);
            _hwnd = IntPtr.Zero;
        }
        _source?.RemoveHook(WndProc);
        _source = null;
    }
}
