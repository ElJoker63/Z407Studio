using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Z407Control.Services;

public sealed record UpdateInfo(
    string Tag,
    Version Version,
    string Name,
    string Notes,
    string HtmlUrl,
    string DownloadUrl,
    string Sha256Url,
    long Size,
    DateTime PublishedAtUtc);

/// <summary>
/// Busca la última release en GitHub, descarga Z407Studio.exe verificando su SHA-256
/// y prepara el reemplazo del ejecutable en marcha mediante un script oculto.
/// </summary>
public static class UpdateService
{
    public const string Repository = "ElJoker63/Z407Studio";
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(12);

    private const string LatestReleaseApi = "https://api.github.com/repos/" + Repository + "/releases/latest";

    public static Version CurrentVersion { get; } = GetCurrentVersion();

    public static string UpdatesFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Z407Studio", "updates");

    private static readonly HttpClient Http = CreateHttpClient();

    private static Version GetCurrentVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0, 0);
        return new Version(
            Math.Max(v.Major, 0),
            Math.Max(v.Minor, 0),
            Math.Max(v.Build, 0),
            Math.Max(v.Revision, 0));
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            $"Z407Studio/{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    /// <summary>Devuelve la release más reciente solo si es más nueva que la versión actual.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        var latest = await FetchLatestAsync(ct).ConfigureAwait(false);
        if (latest is null || latest.Version <= CurrentVersion)
            return null;

        if (string.IsNullOrEmpty(latest.DownloadUrl) || string.IsNullOrEmpty(latest.Sha256Url))
            throw new InvalidDataException("La última release no incluye Z407Studio.exe o su archivo .sha256.");

        return latest;
    }

    private static async Task<UpdateInfo?> FetchLatestAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));

        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);

        var root = doc.RootElement;
        if (GetBool(root, "draft") || GetBool(root, "prerelease"))
            return null;

        var tag = GetString(root, "tag_name");
        var version = ParseTag(tag);
        if (version is null)
            return null;

        string exeUrl = string.Empty;
        string shaUrl = string.Empty;
        long size = 0;

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = GetString(asset, "name");
                var url = GetString(asset, "browser_download_url");
                if (string.IsNullOrEmpty(url))
                    continue;

                if (string.Equals(name, "Z407Studio.exe", StringComparison.OrdinalIgnoreCase))
                {
                    exeUrl = url;
                    if (asset.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out var parsed))
                        size = parsed;
                }
                else if (string.Equals(name, "Z407Studio.exe.sha256", StringComparison.OrdinalIgnoreCase))
                {
                    shaUrl = url;
                }
            }
        }

        DateTime published = DateTime.MinValue;
        var publishedRaw = GetString(root, "published_at");
        if (!string.IsNullOrEmpty(publishedRaw))
        {
            DateTime.TryParse(publishedRaw, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out published);
        }

        return new UpdateInfo(
            Tag: string.IsNullOrWhiteSpace(tag) ? $"v{version}" : tag!.Trim(),
            Version: version,
            Name: GetString(root, "name"),
            Notes: GetString(root, "body"),
            HtmlUrl: GetString(root, "html_url"),
            DownloadUrl: exeUrl,
            Sha256Url: shaUrl,
            Size: size,
            PublishedAtUtc: published);
    }

    private static string GetString(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
    }

    private static bool GetBool(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;
    }

    public static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return null;

        var text = tag.Trim();
        if (text.StartsWith("refs/tags/", StringComparison.OrdinalIgnoreCase))
            text = text["refs/tags/".Length..];
        if (text.Length > 0 && (text[0] == 'v' || text[0] == 'V'))
            text = text[1..];

        var cut = text.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut >= 0)
            text = text[..cut];

        if (!Version.TryParse(text, out var parsed))
            return null;

        return new Version(
            Math.Max(parsed.Major, 0),
            Math.Max(parsed.Minor, 0),
            Math.Max(parsed.Build, 0),
            Math.Max(parsed.Revision, 0));
    }

    /// <summary>
    /// Descarga Z407Studio.exe a la carpeta de actualizaciones, comprueba su SHA-256
    /// contra el asset de la release y devuelve la ruta del ejecutable verificado.
    /// </summary>
    public static async Task<string> DownloadAndVerifyAsync(
        UpdateInfo info,
        IProgress<double>? progress,
        Action<string>? stage,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(info.DownloadUrl) || string.IsNullOrEmpty(info.Sha256Url))
            throw new InvalidDataException("La release no tiene los archivos de descarga esperados.");

        Directory.CreateDirectory(UpdatesFolder);

        var finalPath = Path.Combine(UpdatesFolder, $"Z407Studio-{info.Tag}.exe");
        var tempPath = finalPath + ".download";

        stage?.Invoke("Descargando actualización…");

        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(10));

            using var response = await Http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            long total = response.Content.Headers.ContentLength ?? info.Size;
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            await using var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            var buffer = new byte[81920];
            long readTotal = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                readTotal += read;
                if (total > 0)
                    progress?.Report(Math.Clamp(readTotal / (double)total, 0d, 1d));
            }
        }

        stage?.Invoke("Verificando SHA-256…");

        var expected = await FetchExpectedSha256Async(info, ct).ConfigureAwait(false);
        string actual;
        await using (var fs = File.OpenRead(tempPath))
        {
            var hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
            actual = Convert.ToHexStringLower(hash);
        }

        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(tempPath); } catch { }
            throw new InvalidDataException("El SHA-256 del ejecutable descargado no coincide con la release.");
        }

        File.Move(tempPath, finalPath, overwrite: true);
        progress?.Report(1d);
        return finalPath;
    }

    private static async Task<string> FetchExpectedSha256Async(UpdateInfo info, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        var text = await Http.GetStringAsync(info.Sha256Url, timeout.Token).ConfigureAwait(false);
        var token = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (token is null || token.Length != 64 || !token.All(Uri.IsHexDigit))
            throw new InvalidDataException("El archivo .sha256 de la release no tiene un formato válido.");

        return token.ToLowerInvariant();
    }

    /// <summary>
    /// Lanza un script oculto que espera a que esta instancia termine, sustituye el .exe
    /// por la versión descargada y vuelve a abrir la app.
    /// </summary>
    public static void StartApplyAndRestart(string downloadedExe)
    {
        var target = Environment.ProcessPath;
        if (string.IsNullOrEmpty(target) ||
            !string.Equals(Path.GetFileName(target), "Z407Studio.exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Esta ejecución no se puede auto-actualizar. Descarga la versión nueva desde GitHub.");
        }

        var targetDir = Path.GetDirectoryName(target);
        if (string.IsNullOrEmpty(targetDir))
            throw new InvalidOperationException("No se pudo determinar la carpeta de la aplicación.");

        try
        {
            var probe = Path.Combine(targetDir, $".z407-write-test-{Environment.ProcessId}.tmp");
            File.WriteAllBytes(probe, Array.Empty<byte>());
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "No se puede escribir en la carpeta de la app; descarga la versión nueva desde GitHub.", ex);
        }

        Directory.CreateDirectory(UpdatesFolder);
        var scriptPath = Path.Combine(UpdatesFolder, "apply-update.ps1");
        const string script = """
            $ErrorActionPreference = 'SilentlyContinue'
            $oldPid = [int]$args[0]
            $source  = [string]$args[1]
            $target  = [string]$args[2]
            try { Wait-Process -Id $oldPid -Timeout 25 -ErrorAction SilentlyContinue } catch { }
            Start-Sleep -Milliseconds 300
            for ($i = 0; $i -lt 80; $i++) {
                try {
                    Copy-Item -LiteralPath $source -Destination $target -Force -ErrorAction Stop
                    break
                } catch {
                    Start-Sleep -Milliseconds 400
                }
            }
            Start-Process -FilePath $target -WorkingDirectory (Split-Path -Parent $target)
            Remove-Item -LiteralPath $source -Force
            Remove-Item -LiteralPath $PSCommandPath -Force
            """;
        File.WriteAllText(scriptPath, script, new UTF8Encoding(false));

        var arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\" " +
                        $"{Environment.ProcessId} \"{downloadedExe}\" \"{target}\"";
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        Process.Start(psi);
    }

    /// <summary>Diagnóstico --update-check: última release de GitHub y si aplica a esta versión.</summary>
    public static async Task<string> ProbeAsync()
    {
        var sb = new StringBuilder();
        var current = CurrentVersion;
        sb.AppendLine($"current={current.Major}.{current.Minor}.{current.Build}");
        try
        {
            var latest = await FetchLatestAsync(CancellationToken.None).ConfigureAwait(false);
            if (latest is null)
            {
                sb.AppendLine("latest=<ninguna>");
                sb.AppendLine("update=false");
                return sb.ToString();
            }

            sb.AppendLine($"latest={latest.Tag} ({latest.Version.Major}.{latest.Version.Minor}.{latest.Version.Build})");
            sb.AppendLine($"update={(latest.Version > current ? "true" : "false")}");
            sb.AppendLine($"url={latest.HtmlUrl}");
            sb.AppendLine($"asset={latest.DownloadUrl} size={latest.Size}");
            sb.AppendLine($"sha256={latest.Sha256Url}");
            sb.AppendLine($"published={latest.PublishedAtUtc:O}");
            sb.AppendLine("notes:");
            sb.AppendLine(latest.Notes);
        }
        catch (Exception ex)
        {
            sb.AppendLine($"error={ex.GetType().Name}: {ex.Message}");
        }
        return sb.ToString();
    }
}
