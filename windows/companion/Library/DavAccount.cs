using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SuperAssist;

// One shared destination, independent opt-ins for each data category.
internal sealed record DavAccount(string Url, string User, string Password, string Folder)
{
    // Keep the existing Android wire directory on fresh setups.
    public const string DefaultFolder = "CyIME";
    internal static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SuperAssist", "Library");
    private static readonly string FileName = Path.Combine(Home, "webdav.dat");
    private static readonly object Gate = new();
    private static DavAccount? current;
    private static bool initialized;
    public static event Action? Changed;

    [JsonIgnore]
    public string Binding => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { Url, User, Folder })));
    public override string ToString() => "WebDAV";

    public static DavAccount Create(string url, string user, string password, string folder)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 ||
            uri.Fragment.Length != 0 || string.IsNullOrEmpty(uri.Host))
            throw new InvalidDataException("请填写 HTTPS WebDAV 地址，账号和密码请单独填写。");
        string[] segments = folder.Trim().Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(p => p is "." or ".." || p.Contains('\\') || p.Any(char.IsControl) || string.IsNullOrWhiteSpace(p)))
            throw new InvalidDataException("目录名称无效。");
        if (string.IsNullOrWhiteSpace(user) || user.Contains(':') || user.Any(char.IsControl) || string.IsNullOrEmpty(password))
            throw new InvalidDataException("请填写账号和应用密码。");
        return new(uri.AbsoluteUri.TrimEnd('/'), user.Trim(), password, string.Join('/', segments));
    }

    public static DavAccount? Load()
    {
        lock (Gate)
        {
            if (initialized) return current;
            try
            {
                if (File.Exists(FileName) && new FileInfo(FileName).Length < 65536)
                {
                    var bytes = ProtectedData.Unprotect(File.ReadAllBytes(FileName), null, DataProtectionScope.CurrentUser);
                    try
                    {
                        if (JsonSerializer.Deserialize<DavAccount>(bytes) is { } x)
                            current = Create(x.Url, x.User, x.Password, x.Folder);
                    }
                    finally { CryptographicOperations.ZeroMemory(bytes); }
                }
            }
            catch (Exception e) when (e is CryptographicException or IOException or JsonException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
            {
                // A broken credential must never trigger a fallback to another account.
                current = null;
            }
            initialized = true;
            return current;
        }
    }

    internal static void Save(DavAccount? account, bool persist)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Home);
            if (persist && account != null)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(account);
                string temp = FileName + "." + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllBytes(temp, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
                    File.Move(temp, FileName, true);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(bytes);
                    File.Delete(temp);
                }
            }
            else File.Delete(FileName);
            current = account;
            initialized = true;
        }
        Changed?.Invoke();
    }
}
