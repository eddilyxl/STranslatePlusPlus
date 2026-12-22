using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Memory;
using WindowsInput;

namespace STranslate.Helpers;

public class ClipboardHelper
{
    private static readonly InputSimulator _inputSimulator = new();

    /// <summary>
    ///     使用 SendInput API 模拟 Ctrl+C 或 Ctrl+V 键盘输入。
    /// </summary>
    /// <param name="isCopy">如果为 true，则模拟 Ctrl+C；否则模拟 Ctrl+V。</param>
    public static void SendCtrlCV(bool isCopy = true)
    {
        // 先清理可能存在的按键状态 ！！！很重要否则模拟复制会失败
        _inputSimulator.Keyboard.KeyUp(VirtualKeyCode.CONTROL);
        _inputSimulator.Keyboard.KeyUp(VirtualKeyCode.LCONTROL);
        _inputSimulator.Keyboard.KeyUp(VirtualKeyCode.RCONTROL);
        _inputSimulator.Keyboard.KeyUp(VirtualKeyCode.MENU);
        _inputSimulator.Keyboard.KeyUp(VirtualKeyCode.LMENU);
        _inputSimulator.Keyboard.KeyUp(VirtualKeyCode.RMENU);
        _inputSimulator.Keyboard.KeyUp(VirtualKeyCode.LWIN);
        _inputSimulator.Keyboard.KeyUp(VirtualKeyCode.RWIN);
        _inputSimulator.Keyboard.KeyUp(VirtualKeyCode.SHIFT);
        _inputSimulator.Keyboard.KeyUp(VirtualKeyCode.LSHIFT);
        _inputSimulator.Keyboard.KeyUp(VirtualKeyCode.RSHIFT);

        if (isCopy)
            _inputSimulator.Keyboard.ModifiedKeyStroke(VirtualKeyCode.CONTROL, VirtualKeyCode.VK_C);
        else
            _inputSimulator.Keyboard.ModifiedKeyStroke(VirtualKeyCode.CONTROL, VirtualKeyCode.VK_V);
    }

    /// <summary>
    ///     获取当前选中的文本。
    /// </summary>
    /// <param name="timeout">超时时间（以毫秒为单位），默认500ms</param>
    /// <param name="cancellation">可以用来取消工作的取消标记</param>
    /// <returns>返回当前选中的文本。</returns>
    public static Task<string?> GetSelectedTextAsync(int timeout = 500, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        uint originalSequence = PInvoke.GetClipboardSequenceNumber();
        SendCtrlCV();
        return ReadSelectionAsync(originalSequence, timeout, () => PInvoke.GetClipboardSequenceNumber(),
            GetTextAsync, cancellation);
    }

    internal static async Task<string?> ReadSelectionAsync(uint original, int timeout, Func<uint> sequence,
        Func<CancellationToken, Task<string?>> read, CancellationToken cancellation)
    {
        var deadline = Environment.TickCount64 + timeout;
        while (sequence() == original)
        {
            cancellation.ThrowIfCancellationRequested();
            if (Environment.TickCount64 >= deadline) return null;
            await Task.Delay(10, cancellation).ConfigureAwait(false);
        }
        // 部分应用先更新序列号，再异步提供文本。
        await Task.Delay(30, cancellation).ConfigureAwait(false);
        return (await read(cancellation).ConfigureAwait(false))?.Trim();
    }

    #region TextCopy

    private static readonly uint[] SupportedFormats =
    [
        CF_UNICODETEXT,
        CF_TEXT,
        CF_OEMTEXT,
        CustomFormat1,
        CustomFormat2,
        CustomFormat3,
        CustomFormat4,
        CustomFormat5,
    ];

    private const uint CF_TEXT = 1; // ANSI 文本
    private const uint CF_UNICODETEXT = 13; // Unicode 文本
    private const uint CF_OEMTEXT = 7; // OEM 文本
    private const uint CF_DIB = 16; // 位图（保留常量但不参与文本读取）
    private const uint CustomFormat1 = 49499; // 自定义格式 1
    private const uint CustomFormat2 = 49290; // 自定义格式 2
    private const uint CustomFormat3 = 49504; // 自定义格式 3
    private const uint CustomFormat4 = 50103; // 自定义格式 4
    private const uint CustomFormat5 = 50104; // 自定义格式 5

    // https://github.com/CopyText/TextCopy/blob/main/src/TextCopy/WindowsClipboard.cs

    public static void SetText(string text)
    {
        TryOpenClipboard();

        InnerSet(text);
    }

    public static Task SetTextAsync(string text)
    {
        return Task.Run(() => SetText(text));
    }

    private static unsafe void InnerSet(string text)
    {
        PInvoke.EmptyClipboard();
        HGLOBAL hGlobal = default;
        try
        {
            var bytes = (text.Length + 1) * 2;
            hGlobal = PInvoke.GlobalAlloc(GLOBAL_ALLOC_FLAGS.GMEM_MOVEABLE, (nuint)bytes);

            if (hGlobal.IsNull) throw new Win32Exception(Marshal.GetLastWin32Error());

            var target = PInvoke.GlobalLock(hGlobal);

            if (target == null) throw new Win32Exception(Marshal.GetLastWin32Error());

            try
            {
                var textBytes = Encoding.Unicode.GetBytes(text + '\0');
                Marshal.Copy(textBytes, 0, (IntPtr)target, textBytes.Length);
            }
            finally
            {
                PInvoke.GlobalUnlock(hGlobal);
            }

            // 修复：直接传递 hGlobal.Value（IntPtr）而不是 HGLOBAL
            if (PInvoke.SetClipboardData(CF_UNICODETEXT, new HANDLE(hGlobal.Value)).IsNull) throw new Win32Exception(Marshal.GetLastWin32Error());

            hGlobal = default;
        }
        finally
        {
            if (!hGlobal.IsNull) PInvoke.GlobalFree(hGlobal);

            PInvoke.CloseClipboard();
        }
    }

    // 前几次快速重试，之后退避；总等待上限仍为 900ms。
    internal static ReadOnlySpan<int> RetryDelays => [10, 20, 40, 80, 100, 100, 100, 100, 100, 100, 150];

    private static void TryOpenClipboard()
    {
        foreach (var delay in RetryDelays)
        {
            if (PInvoke.OpenClipboard(default)) return;
            Thread.Sleep(delay);
        }
        if (!PInvoke.OpenClipboard(default)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public static string? GetText()
    {
        TryOpenClipboard();
        return InnerGet();
    }

    public static Task<string?> GetTextAsync() => GetTextAsync(default);

    internal static Task<string?> GetTextAsync(CancellationToken cancellation) =>
        Task.Run(async () =>
        {
            // 打开、读取和释放必须在同一线程上，只有打开失败时才异步等待。
            for (var i = 0; i < RetryDelays.Length; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (PInvoke.OpenClipboard(default)) return InnerGet();
                await Task.Delay(RetryDelays[i], cancellation).ConfigureAwait(false);
            }
            cancellation.ThrowIfCancellationRequested();
            if (!PInvoke.OpenClipboard(default)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return InnerGet();
        }, cancellation);

    private static Encoding GetOemEncoding()
    {
        try
        {
            // 使用真实 OEM 代码页；不可用时回退到系统默认编码
            var cp = (int)PInvoke.GetOEMCP();
            return Encoding.GetEncoding(cp);
        }
        catch
        {
            return Encoding.Default;
        }
    }

    private static unsafe string? InnerGet()
    {
        HANDLE handle = default;
        void* pointer = null;

        try
        {
            foreach (var format in SupportedFormats)
            {
                if (!PInvoke.IsClipboardFormatAvailable(format)) continue;
                handle = PInvoke.GetClipboardData(format);
                if (handle.IsNull) continue;

                pointer = PInvoke.GlobalLock(new HGLOBAL(handle.Value));
                if (pointer == null) continue;

                var size = PInvoke.GlobalSize(new HGLOBAL(handle.Value));
                if (size <= 0)
                {
                    // 修复：避免锁泄漏
                    PInvoke.GlobalUnlock(new HGLOBAL(handle.Value));
                    pointer = null;
                    continue;
                }

                var buffer = new ReadOnlySpan<byte>(pointer, checked((int)size));
                var encoding = format switch
                {
                    CF_UNICODETEXT => Encoding.Unicode, // UTF-16LE
                    CF_TEXT => Encoding.Default,        // ANSI（系统ACP）
                    CF_OEMTEXT => GetOemEncoding(),     // OEM（可进一步改为 OEM 代码页，见下备注）
                    _ => Encoding.UTF8                  // 自定义格式按 UTF-8 尝试
                };

                return DecodeText(buffer, encoding);
            }
        }
        finally
        {
            if (pointer != null) PInvoke.GlobalUnlock(new HGLOBAL(handle.Value));
            PInvoke.CloseClipboard();
        }

        return null;
    }

    internal static string DecodeText(ReadOnlySpan<byte> buffer, Encoding encoding)
    {
        // UTF-16 的终止符必须在字符边界匹配，不能按单个零字节截断。
        var end = encoding == Encoding.Unicode
            ? MemoryMarshal.Cast<byte, char>(buffer).IndexOf('\0') * sizeof(char)
            : buffer.IndexOf((byte)0);
        return encoding.GetString(end < 0 ? buffer : buffer[..end]);
    }

    #endregion
}
