using STranslate.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using STranslate.Core;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace STranslate.Tests;

public class MainWindowOperationLifecycleTests
{
    [Fact]
    public void RepeatingRecentTextDoesNotEvictOtherEntries()
    {
        var recent = Enumerable.Range(0, 100).Select(i => i.ToString()).ToList();
        MainWindowViewModel.RememberRecentText(recent, "4");
        Assert.Equal("99", recent[^1]);
        MainWindowViewModel.RememberRecentText(recent, "new");
        Assert.Equal(100, recent.Count);
        Assert.Equal("new", recent[0]);
        Assert.Equal("98", recent[^1]);
    }

    [Fact]
    public void CancelAllOperationsCancelsManualTranslationTokens()
    {
        var viewModel = (MainWindowViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainWindowViewModel));
        var tokenSource = new CancellationTokenSource();
        SetField(viewModel, "_manualTranslationTaskLock", new object());
        SetField(viewModel, "_manualTranslationTaskTokens", new Dictionary<string, CancellationTokenSource>
        {
            ["test"] = tokenSource
        });

        typeof(MainWindowViewModel)
            .GetMethod("CancelAllOperations", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(viewModel, null);

        Assert.True(tokenSource.IsCancellationRequested);
        tokenSource.Dispose();
    }

    [Fact]
    public async Task AutoUpdateDisposeDoesNotWaitForAnInFlightCheck()
    {
        var service = new AutoUpdateCheckerService(
            NullLogger<AutoUpdateCheckerService>.Instance,
            new Settings(),
            null!);
        var pendingCheck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        typeof(AutoUpdateCheckerService)
            .GetField("_backgroundLoopTask", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(service, pendingCheck.Task);

        var disposeTask = Task.Run(service.Dispose);
        try
        {
            await disposeTask.WaitAsync(TimeSpan.FromSeconds(1));
        }
        finally
        {
            pendingCheck.TrySetResult();
            await disposeTask.WaitAsync(TimeSpan.FromSeconds(1));
        }
    }

    private static void SetField(MainWindowViewModel viewModel, string name, object value) =>
        typeof(MainWindowViewModel)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(viewModel, value);
}
