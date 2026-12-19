using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace SMMDownloader.Avalonia.Services;

/// <summary>The OAuth client of the app. Only builds that contain google-oauth.json offer Google Drive.</summary>
public sealed record GoogleOAuthClient(string ClientId, string ClientSecret)
{
    private const string ResourceName = "SMMDownloader.Avalonia.google-oauth.json";

    /// <summary>The client built into the app (the JSON Google offers for desktop apps), or null.</summary>
    public static GoogleOAuthClient? LoadEmbedded()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
        return stream == null ? null : Parse(stream);
    }

    public static GoogleOAuthClient? Parse(Stream json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var installed = document.RootElement.GetProperty("installed");
            var id = installed.GetProperty("client_id").GetString();
            var secret = installed.GetProperty("client_secret").GetString();
            return string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(secret) ? null : new GoogleOAuthClient(id, secret);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>Google no longer accepts the saved sign-in (access withdrawn or expired): sign in again.</summary>
public sealed class GoogleSignInExpiredException() : Exception("Google sign-in expired");

/// <summary>The saved sign-in. It never leaves this computer except to Google itself.</summary>
public sealed record GoogleSignIn(string RefreshToken, string? Email);

/// <summary>
/// Keeps the sign-in in one file next to the app data: encrypted for the Windows user, on other systems readable
/// only by the user. The file is never part of a backup (see <see cref="BackupService.IsBackedUp"/>).
/// </summary>
public sealed class GoogleSignInStore(string dataDirectory)
{
    public const string FileName = "google-drive.token";

    private readonly string _path = Path.Combine(dataDirectory, FileName);

    public GoogleSignIn? Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return null;
            }

            var bytes = File.ReadAllBytes(_path);
            if (OperatingSystem.IsWindows())
            {
                bytes = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
            }

            return JsonSerializer.Deserialize<GoogleSignIn>(bytes) is { RefreshToken.Length: > 0 } signIn ? signIn : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            return null; // unreadable (other user, copied file): sign in again
        }
    }

    public void Save(GoogleSignIn signIn)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(signIn);
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllBytes(_path, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
            return;
        }

        File.Delete(_path);
        using var stream = new FileStream(_path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
        stream.Write(bytes);
    }

    public void Delete() => File.Delete(_path);
}
