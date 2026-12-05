using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using FragClips.Core.Updates;

namespace FragClips.EngineHost.Updates;

internal sealed record UpdateCheckResult(bool IsUpdateAvailable, SemanticVersion CurrentVersion, UpdateRelease? Latest, string Message);

/// <summary>
/// Checks GitHub Releases over HTTPS, streams MSI installers with progress reporting,
/// verifies SHA-256 digests when provided, and hands off cleanly to Windows Installer (msiexec).
/// </summary>
internal static class GitHubUpdater
{
    private const long MaxInstallerBytes = 512L * 1024 * 1024; // 512 MiB hard safety cap
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(15)
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("FragClips", "0.1"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static async Task<UpdateCheckResult> CheckLatestAsync(string rawRepository, string currentVersionText, CancellationToken token)
    {
        if (!SemanticVersion.TryParse(currentVersionText, out var current))
            current = new SemanticVersion(0, 1, 0, "alpha");

        var slug = GitHubReleaseParser.NormalizeRepositorySlug(rawRepository);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        var latestUrl = $"https://api.github.com/repos/{slug}/releases/latest";
        using var response = await Http.GetAsync(latestUrl, timeout.Token);

        string json;
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            // Fallback for repos that currently only publish prereleases (e.g. 0.2.0-alpha).
            using var fallback = await Http.GetAsync($"https://api.github.com/repos/{slug}/releases?per_page=1", timeout.Token);
            if (fallback.StatusCode == HttpStatusCode.NotFound)
                return new UpdateCheckResult(false, current, null, $"No se encontró el repositorio o releases en github.com/{slug}.");
            fallback.EnsureSuccessStatusCode();
            json = await fallback.Content.ReadAsStringAsync(timeout.Token);
        }
        else if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            return new UpdateCheckResult(false, current, null, "Límite temporal de consultas de GitHub alcanzado. Intenta de nuevo en unos minutos.");
        }
        else
        {
            response.EnsureSuccessStatusCode();
            json = await response.Content.ReadAsStringAsync(timeout.Token);
        }

        var release = GitHubReleaseParser.ParseLatestReleaseJson(json);
        if (release is null)
            return new UpdateCheckResult(false, current, null, "Todavía no hay ninguna versión publicada en ese repositorio.");

        if (release.ExpectedSha256 is null && release.Sha256AssetUrl is not null)
        {
            try
            {
                var shaText = await Http.GetStringAsync(release.Sha256AssetUrl, timeout.Token);
                if (shaText.Length <= 4096)
                    release = release with { ExpectedSha256 = GitHubReleaseParser.ExtractSha256(shaText) };
            }
            catch { /* Best-effort companion .sha256 lookup */ }
        }

        if (release.Version.CompareTo(current) > 0)
        {
            var hasMsi = release.InstallerUrl is not null;
            var msg = hasMsi
                ? $"Nueva versión disponible: v{release.Version} (actual: v{current})."
                : $"Nueva versión v{release.Version} disponible en GitHub (sin archivo .msi adjunto).";
            if (hasMsi && release.ExpectedSha256 is null)
                msg += " Falta un hash SHA-256 válido; la instalación desde la app está deshabilitada.";
            return new UpdateCheckResult(true, current, release, msg);
        }

        return new UpdateCheckResult(false, current, release, $"FragClips está al día (v{current}).");
    }

    public static async Task<string> DownloadInstallerAsync(
        UpdateRelease release,
        string updatesDirectory,
        IProgress<double>? progress,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(release.InstallerUrl) || string.IsNullOrWhiteSpace(release.InstallerFileName))
            throw new InvalidOperationException("Esta versión no incluye un instalador .msi descargable.");
        if (!GitHubReleaseParser.IsAllowedHttpsUrl(release.InstallerUrl))
            throw new InvalidOperationException("La URL de descarga no pertenece a un dominio HTTPS permitido de GitHub.");
        if (release.InstallerBytes > MaxInstallerBytes)
            throw new InvalidOperationException("El instalador supera el límite máximo permitido (512 MB).");
        if (release.ExpectedSha256 is not { Length: 64 } expectedHash || !expectedHash.All(Uri.IsHexDigit))
            throw new InvalidDataException("La versión no publicó un hash SHA-256 válido. No se ejecutará un instalador sin verificar.");

        var safeName = Path.GetFileName(release.InstallerFileName);
        if (!safeName.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("El archivo de actualización debe ser un instalador .msi.");

        Directory.CreateDirectory(updatesDirectory);
        var finalPath = Path.Combine(updatesDirectory, safeName);
        var partialPath = finalPath + "." + Guid.NewGuid().ToString("N") + ".partial";

        try
        {
            using var response = await Http.GetAsync(release.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri is { } finalUri && !GitHubReleaseParser.IsAllowedHttpsUrl(finalUri.AbsoluteUri))
                throw new InvalidOperationException("La redirección de descarga apunta fuera de GitHub.");

            var totalBytes = response.Content.Headers.ContentLength ?? release.InstallerBytes;
            if (totalBytes > MaxInstallerBytes)
                throw new InvalidOperationException("El instalador supera el límite máximo permitido (512 MB).");

            await using (var remote = await response.Content.ReadAsStreamAsync(token))
            await using (var local = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await remote.ReadAsync(buffer, token)) > 0)
                {
                    received += read;
                    if (received > MaxInstallerBytes)
                        throw new InvalidOperationException("La descarga superó el tamaño máximo permitido.");
                    await local.WriteAsync(buffer.AsMemory(0, read), token);
                    hasher.AppendData(buffer, 0, read);
                    if (totalBytes > 0)
                        progress?.Report(Math.Clamp(received * 100.0 / totalBytes, 0, 100));
                }

                var actualSha = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
                if (release.InstallerBytes > 0 && received != release.InstallerBytes)
                    throw new InvalidDataException("El tamaño descargado no coincide con el instalador publicado.");
                if (!string.Equals(actualSha, expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        "La verificación SHA-256 falló: el archivo descargado no coincide con el hash oficial y fue descartado.");
                }
            }

            File.Move(partialPath, finalPath, overwrite: true);
            progress?.Report(100);
            return finalPath;
        }
        catch
        {
            try { if (File.Exists(partialPath)) File.Delete(partialPath); } catch { }
            throw;
        }
    }

    public static void LaunchInstaller(string msiPath)
    {
        var full = Path.GetFullPath(msiPath);
        if (!File.Exists(full) || !full.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException("No se encontró el instalador .msi descargado.");

        var msiexec = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
        Process.Start(new ProcessStartInfo(msiexec, $"/i \"{full}\"")
        {
            UseShellExecute = true
        });
    }
}
