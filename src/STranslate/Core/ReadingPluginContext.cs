using STranslate.Plugin;
using Microsoft.Extensions.Logging;
using System.Collections.ObjectModel;
using System.Windows;

namespace STranslate.Core;

// 阅读请求只读取独立的配置对象，不能保存提示词或删除原服务配置。
public sealed class ReadingPluginContext(Service service) : IPluginContext
{
    public PluginMetaData MetaData => service.MetaData;
    public ILogger Logger => service.Context.Logger;
    public string GetTranslation(string key) => service.Context.GetTranslation(key);
    public IHttpService HttpService => service.Context.HttpService;
    public IAudioPlayer AudioPlayer => service.Context.AudioPlayer;
    public ISnackbar Snackbar => service.Context.Snackbar;
    public INotification Notification => service.Context.Notification;
    public ImageQuality ImageQuality => service.Context.ImageQuality;
    public T LoadSettingStorage<T>() where T : new() => new PluginStorage<T>(MetaData, service.ServiceID).Load();
    public void SaveSettingStorage<T>() where T : new() { }
    public Window GetPromptEditWindow(ObservableCollection<Prompt> prompts, List<string>? roles = null)
        => throw new NotSupportedException();
    public void ApplyTheme(Window window) => service.Context.ApplyTheme(window);
    public void Dispose() { }
}
