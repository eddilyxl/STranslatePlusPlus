using STranslate.Helpers;
using System.Text;
using System.Windows.Forms;

namespace STranslate.Tests;

public class WindowActivationContextTests
{
    [Fact]
    public void ClipboardRetryBudgetIsBoundedAndNeverSpins()
    {
        var delays = ClipboardHelper.RetryDelays.ToArray();
        Assert.InRange(delays[0], 1, 20);
        Assert.All(delays, delay => Assert.True(delay > 0));
        Assert.Equal(900, delays.Sum());
    }

    [Fact]
    public async Task TimedOutSelectionCannotTranslateThePreviousClipboard()
    {
        static Task<string?> Read(CancellationToken _) => Task.FromResult<string?>(" text ");
        Assert.Null(await ClipboardHelper.ReadSelectionAsync(5, 0, () => 5, Read, default));
        Assert.Equal("text", await ClipboardHelper.ReadSelectionAsync(5, 500, () => 6, Read, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ClipboardHelper.ReadSelectionAsync(5, 500, () => 5, Read, new CancellationToken(true)));
    }

    [Fact]
    public void ColdListenerRecognizesTwoCopiesWhenTheHookOmitsControl()
    {
        var down = false;
        long? pending = null;
        var activations = 0;
        foreach (var tick in new[] { 1000, 1130, 2300, 2450 })
        {
            down = false;
            if (CtrlSameCHelper.IsCopyPress(ref down, key => key == Keys.ControlKey) &&
                CtrlSameCHelper.RegisterCopy(ref pending, tick))
                activations++;
        }
        Assert.Equal(2, activations);
    }

    [Theory]
    [InlineData(Keys.ControlKey, true)]
    [InlineData(Keys.None, false)]
    [InlineData(Keys.ShiftKey, false)]
    [InlineData(Keys.Menu, false)]
    public void OnlyUnmodifiedCopyCountsOncePerPress(Keys modifier, bool expected)
    {
        bool IsDown(Keys key) => modifier != Keys.None && (key == Keys.ControlKey || key == modifier);
        var down = false;
        Assert.Equal(expected, CtrlSameCHelper.IsCopyPress(ref down, IsDown));
        Assert.False(CtrlSameCHelper.IsCopyPress(ref down, IsDown));
        down = false;
        Assert.Equal(expected, CtrlSameCHelper.IsCopyPress(ref down, IsDown));
    }

    [Theory]
    [InlineData(1000L)]
    [InlineData(2147483600L)]
    [InlineData(4294967250L)]
    public void BusyStartupUsesCopyEventTimesAcrossTickRollover(long start)
    {
        long? pending = null;
        Assert.False(CtrlSameCHelper.RegisterCopy(ref pending, start, unchecked((int)start)));
        Assert.True(CtrlSameCHelper.RegisterCopy(ref pending, start + 600, unchecked((int)(start + 120))));
        Assert.False(CtrlSameCHelper.RegisterCopy(ref pending, start + 1800, unchecked((int)(start + 800))));
        Assert.False(CtrlSameCHelper.RegisterCopy(ref pending, start + 1800, unchecked((int)(start + 1500))));
    }

    [Fact]
    public void CompactCopyDefersOnlyTheFirstCopyAndSuppressesItsPair()
    {
        Assert.Equal(100, CtrlSameCHelper.MonitorDelay(null, null, 0));
        Assert.Equal(540, CtrlSameCHelper.MonitorDelay(10, null, 20));
        Assert.Null(CtrlSameCHelper.MonitorDelay(null, 500, 510));
        Assert.Equal(100, CtrlSameCHelper.MonitorDelay(null, 500, 801));
        Assert.Equal(550, CtrlSameCHelper.MonitorDelay(510, 500, 510));
        int hash = "test".GetHashCode(StringComparison.Ordinal);
        Assert.True(CtrlSameCHelper.MatchesCopy(500, hash, " test ", 901));
        Assert.False(CtrlSameCHelper.MatchesCopy(500, hash, "other", 901));
        Assert.False(CtrlSameCHelper.MatchesCopy(500, hash, "test", 2600));
    }

    [Theory]
    [InlineData("A中日한é")]
    [InlineData("")]
    [InlineData("a\u0100b")]
    public void ClipboardDecodingRespectsTheFirstAlignedTerminator(string text)
    {
        foreach (var encoding in new[] { Encoding.Unicode, Encoding.UTF8 })
        {
            var bytes = encoding.GetBytes(text + "\0ignored");
            Assert.Equal(text, ClipboardHelper.DecodeText(bytes, encoding));
            Assert.Equal(text, ClipboardHelper.DecodeText(encoding.GetBytes(text), encoding));
        }
    }

    [Fact]
    public void CopyPairsConsumeBothPressesAndExpiredCopiesStartANewPair()
    {
        long? pending = null;
        Assert.False(CtrlSameCHelper.RegisterCopy(ref pending, 0));
        Assert.True(CtrlSameCHelper.RegisterCopy(ref pending, 500));
        Assert.False(CtrlSameCHelper.RegisterCopy(ref pending, 510));
        Assert.False(CtrlSameCHelper.RegisterCopy(ref pending, 1011));
        Assert.True(CtrlSameCHelper.RegisterCopy(ref pending, 1040));
        Assert.Null(pending);
    }

    [Fact]
    public void DefaultsToNormal()
    {
        Assert.Equal(WindowActivationMode.Normal, WindowActivationContext.Current);
    }

    [Fact]
    public void PushRestoresPreviousModeWhenDisposed()
    {
        using (WindowActivationContext.Push(WindowActivationMode.ForceForeground))
        {
            Assert.Equal(WindowActivationMode.ForceForeground, WindowActivationContext.Current);
        }

        Assert.Equal(WindowActivationMode.Normal, WindowActivationContext.Current);
    }

    [Fact]
    public void NestedScopeRestoresOuterMode()
    {
        using (WindowActivationContext.Push(WindowActivationMode.ForceForeground))
        {
            using (WindowActivationContext.Push(WindowActivationMode.Normal))
            {
                Assert.Equal(WindowActivationMode.Normal, WindowActivationContext.Current);
            }

            Assert.Equal(WindowActivationMode.ForceForeground, WindowActivationContext.Current);
        }
    }

    [Fact]
    public void ScopeRestoresModeAfterException()
    {
        Action action = () =>
        {
            using var _ = WindowActivationContext.Push(WindowActivationMode.ForceForeground);
            throw new InvalidOperationException("boom");
        };

        Assert.Throws<InvalidOperationException>(action);

        Assert.Equal(WindowActivationMode.Normal, WindowActivationContext.Current);
    }

    [Fact]
    public async Task ModeFlowsAcrossAwait()
    {
        using var _ = WindowActivationContext.Push(WindowActivationMode.ForceForeground);

        await Task.Yield();

        Assert.Equal(WindowActivationMode.ForceForeground, WindowActivationContext.Current);
    }

    [Fact]
    public async Task ConcurrentAsyncFlowsRemainIsolated()
    {
        var forceScopeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var normalFlowObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var forceFlow = Task.Run(async () =>
        {
            using var _ = WindowActivationContext.Push(WindowActivationMode.ForceForeground);
            forceScopeEntered.SetResult();
            await normalFlowObserved.Task;
            return WindowActivationContext.Current;
        });

        var normalFlow = Task.Run(async () =>
        {
            await forceScopeEntered.Task;
            var mode = WindowActivationContext.Current;
            normalFlowObserved.SetResult();
            return mode;
        });

        var results = await Task.WhenAll(forceFlow, normalFlow);

        Assert.Equal(WindowActivationMode.ForceForeground, results[0]);
        Assert.Equal(WindowActivationMode.Normal, results[1]);
        Assert.Equal(WindowActivationMode.Normal, WindowActivationContext.Current);
    }

    [Fact]
    public void SelectUsesActionForCurrentMode()
    {
        var normalResult = WindowActivationContext.Select(
            normal: () => "normal",
            forceForeground: () => "force");

        using var _ = WindowActivationContext.Push(WindowActivationMode.ForceForeground);
        var forceResult = WindowActivationContext.Select(
            normal: () => "normal",
            forceForeground: () => "force");

        Assert.Equal("normal", normalResult);
        Assert.Equal("force", forceResult);
    }
}
