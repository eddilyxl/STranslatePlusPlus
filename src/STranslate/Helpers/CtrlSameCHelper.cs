using Gma.System.MouseKeyHook;
using Serilog;
using System.Windows.Forms;
using System.Windows.Threading;
using Windows.Win32;

namespace STranslate.Helpers;

public static class CtrlSameCHelper
{
    private static CancellationTokenSource? _listener;
    private static long? _firstCopyAt;
    private static long? _pendingSince;
    private static long? _lastPairAt;
    private static int? _compactCopyHash;

    /// <summary>
    /// Ctrl + C 双击事件
    /// </summary>
    public static event Action? OnCtrlSameC;
    internal static event Action? EscapePressed;

    /// <summary>
    /// 启动 Ctrl + C + C 监听
    /// </summary>
    public static void Start()
    {
        if (IsListening) return;

        var ui = Dispatcher.CurrentDispatcher;
        var listener = _listener = new CancellationTokenSource();
        var thread = new Thread(() =>
        {
            try { Listen(ui, listener); }
            finally
            {
                ui.InvokeAsync(() =>
                {
                    if (_listener == listener) Stop();
                    listener.Dispose();
                });
            }
        })
        {
            IsBackground = true,
            Name = "STranslate.CtrlCC"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static void Listen(Dispatcher ui, CancellationTokenSource listener)
    {
        // 独立消息循环避免启动时 UI 阻塞导致系统丢弃键盘钩子。
        var pump = Dispatcher.CurrentDispatcher;
        using var stop = listener.Token.Register(() => pump.BeginInvokeShutdown(DispatcherPriority.Send));
        var cDown = false;
        void Forward(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                if (EscapePressed != null) Dispatch(null);
                return;
            }
            if (e.KeyCode == Keys.C && IsCopyPress(ref cDown, IsDown))
                Dispatch((e as KeyEventArgsExt)?.Timestamp ?? Environment.TickCount);
        }

        void Dispatch(int? timestamp)
        {
            ui.InvokeAsync(() =>
            {
                if (_listener != listener) return;
                if (timestamp is int pressed) OnCopy(pressed);
                else EscapePressed?.Invoke();
            }, DispatcherPriority.Input);
        }

        const int maxAttempts = 4;
        for (var attempt = 1; attempt <= maxAttempts && !listener.IsCancellationRequested; attempt++)
        {
            try
            {
                using var hook = Hook.GlobalEvents();
                hook.KeyUp += (_, e) => { if (e.KeyCode == Keys.C) cDown = false; };
                hook.KeyDown += Forward;
                Log.Information("Ctrl+C+C listener ready");
                Dispatcher.Run();
                return;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Ctrl+C+C listener failed (attempt {Attempt})", attempt);
                if (attempt == maxAttempts || pump.HasShutdownStarted) return;
                if (listener.Token.WaitHandle.WaitOne(500 << (attempt - 1))) return;
            }
        }
    }

    // 钩子线程没有前台窗口的按键消息，不能依赖事件中缓存的修饰键。
    private static bool IsDown(Keys key) => PInvoke.GetAsyncKeyState((int)key) < 0;

    internal static bool IsCopyPress(ref bool cDown, Func<Keys, bool> isDown)
    {
        if (cDown) return false;
        cDown = true;
        return isDown(Keys.ControlKey) && !isDown(Keys.Menu) && !isDown(Keys.ShiftKey);
    }

    /// <summary>
    /// 停止 Ctrl + C + C 监听
    /// </summary>
    public static void Stop()
    {
        var listener = _listener;
        _listener = null;
        listener?.Cancel();
        _firstCopyAt = null;
        _pendingSince = null;
        _lastPairAt = null;
        _compactCopyHash = null;
    }

    /// <summary>
    /// 切换监听状态
    /// </summary>
    public static void Toggle()
    {
        if (IsListening)
            Stop();
        else
            Start();
    }

    /// <summary>
    /// 判断是否正在监听
    /// </summary>
    public static bool IsListening => _listener != null;

    private static void OnCopy(int timestamp)
    {
        var now = Environment.TickCount64;
        _compactCopyHash = null;
        var pair = RegisterCopy(ref _firstCopyAt, now, timestamp);
        _pendingSince = pair ? null : now;
        if (pair && !HotkeyExecutionGuard.ShouldSkipGlobalHotkey())
        {
            if (_lastPairAt == null) Log.Information("First Ctrl+C+C pair received");
            _lastPairAt = now;
            OnCtrlSameC?.Invoke();
        }
    }

    internal static int? CompactMonitorDelay() => MonitorDelay(_pendingSince, _lastPairAt, Environment.TickCount64);

    internal static void RememberCompactCopy(string? text) =>
        _compactCopyHash = text?.GetHashCode(StringComparison.Ordinal);

    // 部分应用在第二次按键后异步更新剪贴板；只过滤本次相同的文本，不保存剪贴板内容。
    internal static bool IsDelayedCompactCopy(string text) =>
        _firstCopyAt == null && MatchesCopy(_lastPairAt, _compactCopyHash, text, Environment.TickCount64);

    internal static bool MatchesCopy(long? pair, int? hash, string text, long now) =>
        pair is long end && now - end is >= 0 and <= 2000 &&
        hash == string.GetHashCode(text.AsSpan().Trim(), StringComparison.Ordinal);

    // 第二次复制由简约浮窗处理；普通单次复制仍交给剪贴板监听器。
    internal static int? MonitorDelay(long? first, long? pair, long now)
    {
        if (first is long start && now - start is >= 0 and <= 500)
            return Math.Max(100, 550 - (int)(now - start));
        return pair is long end && now - end is >= 0 and <= 200 ? null : 100;
    }

    internal static bool RegisterCopy(ref long? firstCopyAt, long now, int? timestamp = null)
    {
        // 用按键时间而不是 UI 出队时间判断间隔，兼容 Windows 32 位时间戳回绕。
        if (timestamp is int pressed) now += unchecked(pressed - (int)now);
        var pair = firstCopyAt is long first && now - first is >= 0 and <= 500;
        firstCopyAt = pair ? null : now;
        return pair;
    }
}
