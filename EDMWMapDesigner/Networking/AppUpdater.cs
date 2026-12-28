using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace EDMWMapDesigner.Networking;

internal sealed record AppRelease(Version Version, Uri Download, long Size, string Sha256);

/// <summary>
/// Finds, downloads and installs newer releases of this fork. A running executable cannot replace itself safely,
/// so the downloaded one is started with <see cref="ApplyArgument"/> and takes the place of the old file.
/// </summary>
internal static class AppUpdater
{
    public const string ApplyArgument = "--apply-update";
    private const string LatestRelease = "https://api.github.com/repos/ottelo9/EDMW-Mod-Studio/releases/latest";
    private const string DownloadPrefix = "https://github.com/ottelo9/EDMW-Mod-Studio/releases/download/";
    private const string AssetName = "EDMW.Mod.Studio.exe";
    private const int MaximumReleaseBytes = 1024 * 1024;
    private const long MaximumDownloadBytes = 1024L * 1024 * 1024;

    public static Version CurrentVersion { get; } = Normalize(typeof(AppUpdater).Assembly.GetName().Version ?? new Version(0, 0, 0));

    /// <summary>Only the published single-file executable can be replaced as a whole.</summary>
    public static bool CanInstall => !File.Exists(Path.Combine(AppContext.BaseDirectory, "EDMW Mod Studio.dll"));

    private static string UpdateDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EDMW Mod Studio", "Updates");

    /// <summary>Returns the latest release, or null when it is not newer than this version.</summary>
    public static async Task<AppRelease?> CheckAsync(CancellationToken cancellationToken)
    {
        using var client = CreateClient();
        client.MaxResponseContentBufferSize = MaximumReleaseBytes;
        client.Timeout = TimeSpan.FromSeconds(20);
        var release = Parse(await client.GetStringAsync(LatestRelease, cancellationToken).ConfigureAwait(false));
        return release.Version > CurrentVersion ? release : null;
    }

    internal static AppRelease Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var tag = document.RootElement.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v'), out var version))
            throw new InvalidDataException("The latest release has no valid version.");
        foreach (var asset in document.RootElement.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != AssetName) continue;
            var address = asset.GetProperty("browser_download_url").GetString() ?? "";
            var digest = asset.GetProperty("digest").GetString() ?? "";
            var size = asset.GetProperty("size").GetInt64();
            if (!address.StartsWith(DownloadPrefix, StringComparison.Ordinal) || size is <= 0 or > MaximumDownloadBytes ||
                !digest.StartsWith("sha256:", StringComparison.Ordinal) || digest.Length != 7 + 64)
                break;
            return new(Normalize(version), new Uri(address), size, digest[7..]);
        }
        throw new InvalidDataException("The latest release has no verifiable executable.");
    }

    /// <summary>Downloads the release and returns the path of the verified executable.</summary>
    public static async Task<string> DownloadAsync(AppRelease release, IProgress<int> progress, CancellationToken cancellationToken)
    {
        // Find out before the download, not after it.
        EnsureReplaceable(Environment.ProcessPath!);
        Directory.CreateDirectory(UpdateDirectory);
        var path = Path.Combine(UpdateDirectory, $"EDMW Mod Studio {release.Version}.exe");
        try
        {
            using var client = CreateClient();
            client.Timeout = Timeout.InfiniteTimeSpan;
            using var response = await client.GetAsync(release.Download, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                await CopyVerifiedAsync(source, target, release, progress, cancellationToken).ConfigureAwait(false);
            return path;
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    internal static async Task CopyVerifiedAsync(Stream source, Stream target, AppRelease release, IProgress<int> progress,
        CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        long total = 0;
        var percent = -1;
        while (true)
        {
            // A connection that stops sending would otherwise never end.
            using var stalled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stalled.CancelAfter(TimeSpan.FromSeconds(60));
            int read;
            try { read = await source.ReadAsync(buffer, stalled.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new IOException("The download stopped responding.");
            }
            if (read == 0) break;
            total += read;
            if (total > release.Size) break;
            hash.AppendData(buffer, 0, read);
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            var current = (int)(total * 100 / release.Size);
            if (current != percent) progress.Report(percent = current);
        }
        if (total != release.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The downloaded file does not match its checksum.");
    }

    /// <summary>Starts the downloaded executable, which waits for this process to end.</summary>
    public static void StartInstallation(string downloaded)
    {
        var start = new ProcessStartInfo(downloaded) { UseShellExecute = false };
        start.ArgumentList.Add(ApplyArgument);
        start.ArgumentList.Add(Environment.ProcessPath!);
        start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows did not start the update.");
    }

    /// <summary>Runs in the downloaded executable: replaces the old file and starts it again.</summary>
    public static int Apply(string target, string processId)
    {
        try
        {
            if (!int.TryParse(processId, out var id) || !File.Exists(target)) throw new InvalidOperationException("The previous version was not found.");
            try
            {
                using var previous = Process.GetProcessById(id);
                if (!previous.WaitForExit(TimeSpan.FromSeconds(60)))
                    throw new InvalidOperationException("The previous version is still running.");
            }
            catch (ArgumentException) { /* It has already ended. */ }
            Replace(Environment.ProcessPath!, target);
        }
        catch (Exception error)
        {
            MessageBox.Show("EDMW Mod Studio could not be updated. The previous version has been kept.\n\n" + error.Message,
                "EDMW Mod Studio", MessageBoxButtons.OK, MessageBoxIcon.Error);
            if (!File.Exists(target)) return 1;
        }
        using var restarted = Process.Start(new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(target)! });
        return restarted is null ? 1 : 0;
    }

    internal static void Replace(string source, string target)
    {
        var backup = target + ".old";
        // Virus scanners can hold a file for a moment after its process has ended.
        for (var attempt = 1; ; attempt++)
        {
            try { File.Move(target, backup, true); break; }
            catch (Exception error) when (attempt < 20 && error is IOException or UnauthorizedAccessException) { Thread.Sleep(500); }
        }
        try { File.Copy(source, target); }
        catch
        {
            File.Move(backup, target, true);
            throw;
        }
        TryDelete(backup);
    }

    /// <summary>Removes the downloaded executable once it has ended after an update.</summary>
    public static async Task CleanUpAsync()
    {
        for (var attempt = 0; attempt < 10 && Directory.Exists(UpdateDirectory); attempt++)
        {
            try { Directory.Delete(UpdateDirectory, true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { await Task.Delay(1000).ConfigureAwait(false); }
        }
    }

    private static void EnsureReplaceable(string executable)
    {
        var probe = executable + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(probe, []); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Mod Studio cannot write to its own folder. Move it to another folder, such as Documents, and try again.", error);
        }
        finally { TryDelete(probe); }
    }

    internal static HttpClient CreateClient()
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("EDMW-Mod-Studio", CurrentVersion.ToString()));
        return client;
    }

    private static Version Normalize(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build));

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal static void Verify()
    {
        static string Json(string tag, string url, string digest) =>
            $$"""{"tag_name":"{{tag}}","assets":[{"name":"SHA256SUMS.txt"},{"name":"{{AssetName}}","size":3,"browser_download_url":"{{url}}","digest":"{{digest}}"}]}""";
        var content = new byte[] { 1, 2, 3 };
        var digest = "sha256:" + Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        var release = Parse(Json("v1.10.0", DownloadPrefix + "v1.10.0/" + AssetName, digest));
        Require(release.Version == new Version(1, 10, 0) && release.Version > new Version(1, 9, 9) && release.Size == 3, "The release was not read.");
        Rejects(() => Parse(Json("v1.10.0", "https://example.com/" + AssetName, digest)), "A foreign download address was accepted.");
        Rejects(() => Parse(Json("v1.10.0", DownloadPrefix + AssetName, "")), "A release without a checksum was accepted.");
        Rejects(() => Parse(Json("latest", DownloadPrefix + AssetName, digest)), "A release without a version was accepted.");

        using var copy = new MemoryStream();
        CopyVerifiedAsync(new MemoryStream(content), copy, release, new Progress<int>(), default).GetAwaiter().GetResult();
        Require(copy.ToArray().SequenceEqual(content), "The download was not stored.");
        foreach (var wrong in new byte[][] { [1, 2], [1, 2, 4], [1, 2, 3, 4] })
            Rejects(() => CopyVerifiedAsync(new MemoryStream(wrong), new MemoryStream(), release, new Progress<int>(), default).GetAwaiter().GetResult(),
                "A damaged download was accepted.");

        var folder = Directory.CreateTempSubdirectory("edmw-update-").FullName;
        try
        {
            var source = Path.Combine(folder, "new.exe");
            var target = Path.Combine(folder, "app.exe");
            File.WriteAllBytes(source, content);
            File.WriteAllBytes(target, [9]);
            Replace(source, target);
            Require(File.ReadAllBytes(target).SequenceEqual(content) && !File.Exists(target + ".old"), "The executable was not replaced.");
            var restored = false;
            try { Replace(Path.Combine(folder, "missing.exe"), target); }
            catch (FileNotFoundException) { restored = true; }
            Require(restored && File.ReadAllBytes(target).SequenceEqual(content), "The previous executable was not restored.");
        }
        finally { Directory.Delete(folder, true); }

        static void Rejects(Action action, string message)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException(message);
        }
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
