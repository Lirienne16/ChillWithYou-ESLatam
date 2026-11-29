using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace ChillWithYouSpanishInstaller;

internal sealed record TranslationUpdateInfo(string Version, string Url, string Sha256);

internal sealed record UpdateManifest(
    string Version,
    string InstallerUrl,
    string Sha256,
    string? Notes,
    TranslationUpdateInfo? Translation);

internal static class UpdateService
{
    public const string ManifestUrl =
        "https://raw.githubusercontent.com/Lirienne16/ChillWithYou-ESLatam/main/update.json";

    public const string TranslationVersion = "2026.11.29";

    public static async Task<UpdateManifest?> FetchAsync(CancellationToken cancellationToken = default)
    {
        using var client = CreateClient();
        using var response = await client.GetAsync(ManifestUrl, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return null;
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonSerializer.DeserializeAsync<UpdateManifest>(stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }, cancellationToken);
    }

    public static bool HasNewerInstaller(UpdateManifest manifest)
    {
        if (!IsNewer(manifest.Version, InstallerCore.ModVersion))
            return false;
        ValidateDownload(manifest.InstallerUrl, manifest.Sha256);
        return true;
    }

    public static bool HasNewerTranslation(UpdateManifest manifest)
    {
        if (manifest.Translation is not { } translation ||
            !SameMajor(manifest.Version, InstallerCore.ModVersion) ||
            !IsNewer(translation.Version, TranslationVersion))
            return false;
        ValidateDownload(translation.Url, translation.Sha256);
        return true;
    }

    public static async Task<byte[]?> DownloadTranslationAsync(
        TranslationUpdateInfo translation,
        CancellationToken cancellationToken = default)
    {
        using var client = CreateClient();
        byte[] content = await client.GetByteArrayAsync(translation.Url, cancellationToken);
        if (!Convert.ToHexString(SHA256.HashData(content)).Equals(translation.Sha256, StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            var parsed = InstallerCore.ParseTranslation(content);
            return parsed.Count >= 1000 ? content : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task<string> DownloadInstallerAsync(
        UpdateManifest update,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string destination = Path.Combine(Path.GetTempPath(),
            $"ChillWithYou_ESLatam_Instalador_{update.Version}.exe");
        string temporary = destination + $".tmp.{Guid.NewGuid():N}";
        try
        {
            using var client = CreateClient();
            using var response = await client.GetAsync(update.InstallerUrl,
                HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            long? total = response.Content.Headers.ContentLength;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long written = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    written += read;
                    if (total is > 0)
                        progress?.Report((int)Math.Clamp(written * 100 / total.Value, 0, 100));
                }
                await output.FlushAsync(cancellationToken);
            }

            string hash;
            await using (var downloaded = File.OpenRead(temporary))
                hash = Convert.ToHexString(await SHA256.HashDataAsync(downloaded, cancellationToken));
            if (!hash.Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("La descarga no coincide con el SHA-256 publicado.");

            File.Move(temporary, destination, overwrite: true);
            progress?.Report(100);
            return destination;
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public static void Launch(string installerPath) =>
        Process.Start(new ProcessStartInfo(installerPath) { UseShellExecute = true });

    private static bool IsNewer(string? remote, string local) =>
        Version.TryParse(remote, out var remoteVersion) &&
        Version.TryParse(local, out var localVersion) &&
        remoteVersion > localVersion;

    private static bool SameMajor(string? remote, string local) =>
        Version.TryParse(remote, out var remoteVersion) &&
        Version.TryParse(local, out var localVersion) &&
        remoteVersion.Major == localVersion.Major;

    private static void ValidateDownload(string url, string sha256)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !(uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("El manifiesto contiene una dirección de descarga inválida.");
        if (sha256.Length != 64 || sha256.Any(character => !Uri.IsHexDigit(character)))
            throw new InvalidDataException("El manifiesto contiene un SHA-256 inválido.");
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("ChillWithYou-ESLatam", InstallerCore.ModVersion));
        return client;
    }
}
