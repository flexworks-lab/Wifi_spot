using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace FlexHotspot;

public sealed record AppRelease(Version Version, string TagName, Uri DownloadUri);

public static class UpdateService
{
    private const string ReleasesApi = "https://api.github.com/repos/flexworks-lab/Wifi_spot/releases/latest";
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FlexHotspot-Updater/1.1");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static async Task<AppRelease?> CheckForLatestReleaseAsync(CancellationToken cancellationToken = default)
    {
        using var response = await Http.GetAsync(ReleasesApi, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        var root = json.RootElement;
        string tag = root.GetProperty("tag_name").GetString() ?? string.Empty;
        string versionText = tag.Trim().TrimStart('v', 'V');

        if (!Version.TryParse(versionText, out var version))
            throw new InvalidDataException($"The latest GitHub release has an invalid version tag: {tag}");

        if (!root.TryGetProperty("assets", out var assets))
            throw new InvalidDataException("The latest GitHub release does not contain build assets.");

        foreach (var asset in assets.EnumerateArray())
        {
            string name = asset.TryGetProperty("name", out var nameElement)
                ? nameElement.GetString() ?? string.Empty
                : string.Empty;

            if (!string.Equals(name, "FlexHotspot-win-x64.zip", StringComparison.OrdinalIgnoreCase))
                continue;

            string urlText = asset.GetProperty("browser_download_url").GetString() ?? string.Empty;
            if (Uri.TryCreate(urlText, UriKind.Absolute, out var downloadUri) &&
                downloadUri.Scheme == Uri.UriSchemeHttps &&
                string.Equals(downloadUri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            {
                return new AppRelease(Normalize(version), tag, downloadUri);
            }
        }

        throw new InvalidDataException("The latest release does not include FlexHotspot-win-x64.zip.");
    }

    public static Version GetCurrentVersion()
    {
        var version = typeof(UpdateService).Assembly.GetName().Version ?? new Version(1, 0, 0);
        return Normalize(version);
    }

    private static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0));

    public static async Task DownloadAndLaunchUpdaterAsync(
        AppRelease release,
        int currentProcessId,
        CancellationToken cancellationToken = default)
    {
        string currentExe = Environment.ProcessPath
            ?? throw new InvalidOperationException("Windows could not determine the app's executable path.");

        if (!string.Equals(Path.GetFileName(currentExe), "FlexHotspot.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The updater can only replace the published FlexHotspot.exe application.");

        string workFolder = Path.Combine(Path.GetTempPath(), "FlexHotspot-update-" + Guid.NewGuid().ToString("N"));
        string archivePath = Path.Combine(workFolder, "FlexHotspot-win-x64.zip");
        string extractFolder = Path.Combine(workFolder, "extracted");
        Directory.CreateDirectory(extractFolder);

        using (var response = await Http.GetAsync(release.DownloadUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var output = new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await input.CopyToAsync(output, cancellationToken);
        }

        ZipFile.ExtractToDirectory(archivePath, extractFolder, overwriteFiles: true);
        string stagedExe = Path.Combine(extractFolder, "FlexHotspot.exe");
        if (!File.Exists(stagedExe))
            throw new InvalidDataException("The downloaded release did not contain FlexHotspot.exe.");

        string scriptPath = Path.Combine(workFolder, "apply-update.ps1");
        string script = BuildApplyScript(
            currentExe,
            stagedExe,
            workFolder,
            currentProcessId);

        await File.WriteAllTextAsync(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);

        var start = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-ExecutionPolicy");
        start.ArgumentList.Add("Bypass");
        start.ArgumentList.Add("-File");
        start.ArgumentList.Add(scriptPath);

        using var updater = Process.Start(start);
        if (updater is null)
            throw new InvalidOperationException("Windows could not start the update helper process.");
    }

    private static string BuildApplyScript(string targetExe, string stagedExe, string workFolder, int processId)
    {
        static string Encode(string value) =>
            Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

        return $@"$ErrorActionPreference = 'Stop'
$target = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{Encode(targetExe)}'))
$source = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{Encode(stagedExe)}'))
$work = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{Encode(workFolder)}'))
$appPid = {processId}

$deadline = (Get-Date).AddSeconds(90)
while ((Get-Process -Id $appPid -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) {{
    Start-Sleep -Milliseconds 500
}}

if (Get-Process -Id $appPid -ErrorAction SilentlyContinue) {{
    exit 2
}}

try {{
    Copy-Item -LiteralPath $source -Destination $target -Force
    Start-Process -FilePath $target -WorkingDirectory (Split-Path -Parent $target)
    Start-Sleep -Seconds 2
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}}
catch {{
    Add-Content -LiteralPath (Join-Path $env:TEMP 'FlexHotspot-update-error.txt') -Value $_.Exception.Message
    exit 3
}}
";
    }
}
