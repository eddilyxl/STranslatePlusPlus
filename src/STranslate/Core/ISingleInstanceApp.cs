using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;

// http://blogs.microsoft.co.il/arik/2010/05/28/wpf-single-instance-application/
// modified to allow single instace restart
namespace STranslate.Core;

/// <summary>
/// <see href="https://github.com/Flow-Launcher/Flow.Launcher"/>
/// </summary>
public interface ISingleInstanceApp
{
    void OnSecondAppStarted();
}

/// <summary>
/// This class checks to make sure that only one instance of 
/// this application is running at a time.
/// </summary>
/// <remarks>
/// Note: this class should be used with some caution, because it does no
/// security checking. For example, if one instance of an app that uses this class
/// is running as Administrator, any other instance, even if it is not
/// running as Administrator, can activate it with command line arguments.
/// For most apps, this will not be much of an issue.
/// </remarks>
public static class SingleInstance<TApplication> where TApplication : Application, ISingleInstanceApp
{
    #region Private Fields

    /// <summary>
    /// String delimiter used in channel names.
    /// </summary>
    private const string Delimiter = ":";

    /// <summary>
    /// Suffix to the channel name.
    /// </summary>
    private const string ChannelNameSuffix = "SingeInstanceIPCChannel";
    private const string InstanceMutexName = "STranslate_Unique_Application_Mutex";
    private const int ConnectionTimeoutMs = 2000;
    private static readonly string ApplicationIdentifier = InstanceMutexName + Environment.UserName;
    private static readonly string ChannelName = string.Concat(ApplicationIdentifier, Delimiter, ChannelNameSuffix);

    /// <summary>
    /// Application mutex.
    /// </summary>
    internal static Mutex? SingleInstanceMutex { get; set; }

    #endregion

    #region Public Methods

    /// <summary>
    /// Checks if the instance of the application attempting to start is the first instance. 
    /// If not, activates the first instance.
    /// </summary>
    /// <returns>True if this is the first instance of the application.</returns>
    public static bool InitializeAsFirstInstance()
    {
        SingleInstanceMutex = new Mutex(true, ApplicationIdentifier, out var firstInstance);
        if (!firstInstance)
            SignalFirstInstance(ChannelName);

        return firstInstance;
    }

    internal static async Task ListenAsync(TApplication application, CancellationToken token)
    {
        try
        {
            await ListenAsync(ChannelName, application.Dispatcher, application.OnSecondAppStarted, token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || application.Dispatcher.HasShutdownStarted) { }
        catch (Exception ex)
        {
            Trace.TraceWarning("Single-instance listener failed: {0}", ex);
        }
    }

    /// <summary>
    /// Cleans up single-instance code, clearing shared resources, mutexes, etc.
    /// </summary>
    public static void Cleanup()
    {
        SingleInstanceMutex?.ReleaseMutex();
        SingleInstanceMutex?.Dispose();
        SingleInstanceMutex = null;
    }

    #endregion

    #region Private Methods

    /// <summary>
    /// Creates a remote server pipe for communication. 
    /// Once receives signal from client, will activate first instance.
    /// </summary>
    internal static async Task ListenAsync(string channel, Dispatcher dispatcher, Action activate, CancellationToken token)
    {
        // 允许低权限进程访问的安全策略
        var pipeSecurity = new PipeSecurity();
        var sid = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        pipeSecurity.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.ReadWrite, AccessControlType.Allow));

        using NamedPipeServerStream pipeServer = NamedPipeServerStreamAcl.Create(
            channel,
            PipeDirection.In,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 0,
            outBufferSize: 0,
            pipeSecurity);
        while (!token.IsCancellationRequested && !dispatcher.HasShutdownStarted)
        {
            await pipeServer.WaitForConnectionAsync(token).ConfigureAwait(false);
            pipeServer.Disconnect();
            await dispatcher.InvokeAsync(activate, DispatcherPriority.Background, token).Task.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Creates a client pipe and sends a signal to server to launch first instance
    /// </summary>
    /// <param name="channelName">Application's IPC channel name.</param>
    private static void SignalFirstInstance(string channelName)
    {
        using NamedPipeClientStream pipeClient = new(".", channelName, PipeDirection.Out);
        try
        {
            pipeClient.Connect(ConnectionTimeoutMs);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Could not notify the running STranslate instance: {0}", ex.Message);
        }
    }

    #endregion
}
