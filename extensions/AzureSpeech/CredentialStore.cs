using System.Security.Cryptography;
using System.Text;

namespace STranslate.Plugin.Tts.AzureSpeech;

public static class CredentialStore
{
    public static string Protect(string key)
    {
        key = key.Trim();
        if (key.Length is < 32 or > 256 || key.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_' && c != '-'))
            throw new ArgumentException("API Key 格式不正确。");
        return Convert.ToBase64String(ProtectedData.Protect(
            Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
    }

    public static string Unprotect(string encrypted)
    {
        if (string.IsNullOrWhiteSpace(encrypted))
            throw new InvalidOperationException("请先填写并保存 Azure Speech API Key。");
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(
                Convert.FromBase64String(encrypted), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            throw new InvalidOperationException("无法解密密钥，请重新填写并保存。", ex);
        }
    }
}
