using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Keyzx;

public static class UpdateConfig
{
    public const string GitHubOwner = "RealBibus";
    public const string GitHubRepo = "Keyzx";
    public const string AppExeName = "Keyzx.exe";
    public static string Repository => $"{GitHubOwner}/{GitHubRepo}";

    public static string UpdateDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Keyzx",
        "updates");
}

public sealed class UpdateInfo
{
    public required string Version { get; init; }
    public required string TagName { get; init; }
    public required string Notes { get; init; }
    public required string AssetName { get; init; }
    public required string DownloadUrl { get; init; }
    public required string Sha256Url { get; init; }
    public long AssetSize { get; init; }
}

public sealed class UpdateService
{
    private static readonly HttpClient Http = CreateClient();
    private UpdateInfo? _pendingUpdate;
    private string? _stagedDirectory;

    public bool InstallOnExit { get; set; }
    public bool HasStagedUpdate => _stagedDirectory != null;

    public static Version CurrentVersion =>
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);

    public async Task<UpdateInfo?> CheckForUpdateAsync()
    {
        _pendingUpdate = null;
        var url = $"https://api.github.com/repos/{UpdateConfig.Repository}/releases/latest";
        using var response = await Http.GetAsync(url);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException(
                $"No releases found for {UpdateConfig.Repository}. Publish a GitHub release first.");
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var document = await JsonDocument.ParseAsync(stream);
        var release = document.RootElement;

        var tag = release.TryGetProperty("tag_name", out var tagElement)
            ? tagElement.GetString() ?? string.Empty
            : string.Empty;
        if (!TryParseVersion(tag, out var version) || version <= CurrentVersion)
        {
            return null;
        }

        if (!release.TryGetProperty("assets", out var assets) || assets.GetArrayLength() == 0)
        {
            throw new InvalidOperationException("The latest release has no files.");
        }

        JsonElement archive = default;
        JsonElement checksum = default;
        var hasArchive = false;
        var hasChecksum = false;

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString() ?? string.Empty;
            if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                && name.Contains("win", StringComparison.OrdinalIgnoreCase))
            {
                if (!hasArchive || (name.Contains("x64", StringComparison.OrdinalIgnoreCase)
                    && !archive.GetProperty("name").GetString()!.Contains("x64", StringComparison.OrdinalIgnoreCase)))
                {
                    archive = asset;
                    hasArchive = true;
                }
            }

            if (name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("sha256", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("checksum", StringComparison.OrdinalIgnoreCase))
            {
                checksum = asset;
                hasChecksum = true;
            }
        }

        if (!hasArchive)
        {
            throw new InvalidOperationException("The release has no Windows ZIP archive.");
        }

        if (!hasChecksum)
        {
            throw new InvalidOperationException("The release has no SHA256 checksum.");
        }

        var archiveName = archive.GetProperty("name").GetString() ?? "Keyzx-win-x64.zip";
        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString() ?? string.Empty;
            if (name.Equals(archiveName + ".sha256", StringComparison.OrdinalIgnoreCase))
            {
                checksum = asset;
                hasChecksum = true;
                break;
            }
        }

        var downloadUrl = archive.GetProperty("browser_download_url").GetString()
            ?? throw new InvalidOperationException("The archive has no download URL.");
        var checksumUrl = checksum.GetProperty("browser_download_url").GetString()
            ?? throw new InvalidOperationException("The checksum has no download URL.");
        var notes = release.TryGetProperty("body", out var notesElement)
            ? notesElement.GetString() ?? string.Empty
            : string.Empty;
        var size = archive.TryGetProperty("size", out var sizeElement) ? sizeElement.GetInt64() : 0;

        _pendingUpdate = new UpdateInfo
        {
            Version = version.ToString(),
            TagName = tag,
            Notes = notes,
            AssetName = archiveName,
            DownloadUrl = downloadUrl,
            Sha256Url = checksumUrl,
            AssetSize = size
        };
        return _pendingUpdate;
    }

    public async Task<string> DownloadAndStageAsync(UpdateInfo info, IProgress<double>? progress = null)
    {
        Directory.CreateDirectory(UpdateConfig.UpdateDir);
        var archivePath = Path.Combine(UpdateConfig.UpdateDir, Path.GetFileName(info.AssetName));
        await DownloadFileAsync(info.DownloadUrl, archivePath, progress);
        if (info.AssetSize > 0 && new FileInfo(archivePath).Length != info.AssetSize)
        {
            TryDelete(archivePath);
            throw new InvalidDataException("The update archive size does not match the release asset.");
        }

        var checksumText = await Http.GetStringAsync(info.Sha256Url);
        var checksumLines = checksumText.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var expectedHash = checksumLines
            .Where(line => line.Contains(info.AssetName, StringComparison.OrdinalIgnoreCase))
            .Concat(checksumLines)
            .SelectMany(line => line.Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            .FirstOrDefault(token => token.Length == 64 && token.All(Uri.IsHexDigit)) ?? string.Empty;
        if (expectedHash.Length != 64)
        {
            TryDelete(archivePath);
            throw new InvalidDataException("The release checksum is invalid.");
        }

        var actualHash = await Sha256FileAsync(archivePath);
        if (!actualHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(archivePath);
            throw new InvalidDataException("The update archive hash does not match.");
        }

        var staging = Path.Combine(UpdateConfig.UpdateDir, "staging-" + info.Version);
        if (Directory.Exists(staging))
        {
            Directory.Delete(staging, true);
        }

        Directory.CreateDirectory(staging);
        ExtractArchiveSafely(archivePath, staging);
        var executable = Directory.EnumerateFiles(staging, UpdateConfig.AppExeName, SearchOption.AllDirectories)
            .FirstOrDefault()
            ?? throw new InvalidDataException($"{UpdateConfig.AppExeName} is missing from the update archive.");
        _stagedDirectory = Path.GetDirectoryName(executable)!;
        return _stagedDirectory;
    }

    public void InstallAndRestart()
    {
        if (_stagedDirectory == null)
        {
            throw new InvalidOperationException("No staged update is available.");
        }

        Directory.CreateDirectory(UpdateConfig.UpdateDir);
        var targetDirectory = AppContext.BaseDirectory.TrimEnd('\\');
        var targetExecutable = Path.Combine(targetDirectory, UpdateConfig.AppExeName);
        var scriptPath = Path.Combine(UpdateConfig.UpdateDir, "apply-update.cmd");
        var pid = Environment.ProcessId;
        var script = $"@echo off\r\nsetlocal\r\n:wait\r\ntasklist /FI \"PID eq {pid}\" 2>NUL | find \"{pid}\" >NUL\r\nif not errorlevel 1 (\r\n    timeout /t 1 /nobreak >NUL\r\n    goto wait\r\n)\r\nrobocopy \"{_stagedDirectory}\" \"{targetDirectory}\" /E /IS /IT /NFL /NDL /NJH /NJS /NP >NUL\r\nif errorlevel 8 (\r\n    start \"\" \"{targetExecutable}\"\r\n    exit /b 1\r\n)\r\nstart \"\" \"{targetExecutable}\"\r\ndel \"%~f0\"\r\n";
        File.WriteAllText(scriptPath, script);

        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"\"{scriptPath}\"\"",
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            CreateNoWindow = true,
            WorkingDirectory = UpdateConfig.UpdateDir
        });
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Keyzx-Updater");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static bool TryParseVersion(string value, out Version version)
    {
        var text = value.Trim().TrimStart('v', 'V');
        var suffix = text.IndexOfAny(new[] { '-', '+' });
        if (suffix >= 0)
        {
            text = text[..suffix];
        }

        return Version.TryParse(text, out version!);
    }

    private static async Task DownloadFileAsync(string url, string destination, IProgress<double>? progress)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        await using var input = await response.Content.ReadAsStreamAsync();
        await using var output = File.Create(destination);
        var buffer = new byte[81920];
        long received = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, 0, buffer.Length)) > 0)
        {
            await output.WriteAsync(buffer, 0, read);
            received += read;
            if (total > 0)
            {
                progress?.Report(Math.Clamp((double)received / total.Value, 0, 1));
            }
        }

        progress?.Report(1);
    }

    private static async Task<string> Sha256FileAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream);
        return Convert.ToHexString(hash);
    }

    private static void ExtractArchiveSafely(string archivePath, string staging)
    {
        var root = Path.GetFullPath(staging).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            var relative = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrWhiteSpace(relative))
            {
                continue;
            }

            var parts = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Any(part => part is ".." or "." || part.Contains(':')))
            {
                throw new InvalidDataException("The update archive contains an unsafe path.");
            }

            var destination = Path.GetFullPath(Path.Combine(staging, relative));
            if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The update archive escapes its staging folder.");
            }

            if (entry.FullName.EndsWith('/'))
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, true);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }
}
