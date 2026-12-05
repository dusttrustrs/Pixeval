// Copyright (c) Pixeval.Extensions.Downloaders.Aria2.
// Licensed under the GPL v3 License.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Pixeval.Extensions.Common;
using Pixeval.Extensions.Downloaders.Aria2.Downloaders.Network;
using Pixeval.Extensions.SDK;

namespace Pixeval.Extensions.Downloaders.Aria2;

public class Aria2Client : IDisposable
{
    private const string DefaultUserAgent =
        "PixivIOSApp/5.8.7 Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/133.0.0.0 Safari/537.36 Edg/133.0.0.0";

    private readonly HttpClient _httpClient = new()
    {
        Timeout = TimeSpan.FromMinutes(10)
    };

    public string EndPoint
    {
        get;
        set
        {
            var trimmed = value?.Trim().TrimEnd('/') ?? "";
            if (trimmed.Length is 0)
            {
                field = "http://localhost:6800";
                return;
            }

            field = trimmed.Contains("://", StringComparison.Ordinal)
                ? trimmed
                : $"http://{trimmed}";
        }
    } = "http://localhost:6800";

    public string Secret { get; set; } = "";

    public string UserAgent { get; set; } = DefaultUserAgent;

    public string Referrer { get; set; } = "https://www.pixiv.net";

    public string RemoteDirectory { get; set; } = "";

    public bool FallbackToDirectHttp { get; set; } = OperatingSystem.IsIOS();

    public async Task DownloadAsync(
        IProgressNotifier notifier,
        string uri,
        string destination,
        CancellationToken token = default)
    {
        try
        {
            var resolvedDestination = ResolveSandboxDestination(destination, uri);
            var cleanFileName = DeriveFileName(resolvedDestination, uri);
            var useRemoteSandboxMode = OperatingSystem.IsIOS() || !string.IsNullOrWhiteSpace(RemoteDirectory);

            if (useRemoteSandboxMode)
            {
                await DownloadForSandboxedEnvironmentAsync(
                    notifier,
                    uri,
                    resolvedDestination,
                    cleanFileName,
                    token);
                return;
            }

            var directory = Path.GetDirectoryName(resolvedDestination);
            if (string.IsNullOrWhiteSpace(directory))
                directory = ResolveTempDirectory();
            _ = Directory.CreateDirectory(directory);

            var options = BuildAria2Options(directory, Path.GetFileName(resolvedDestination));
            await ExecuteAria2DownloadAsync(notifier, uri, options, token);
            if (!File.Exists(resolvedDestination) && FallbackToDirectHttp)
                await DownloadDirectAsync(notifier, uri, resolvedDestination, token);
            notifier.Completed();
        }
        catch (Exception e)
        {
            notifier.Aborted(e);
        }
    }

    private async Task DownloadForSandboxedEnvironmentAsync(
        IProgressNotifier notifier,
        string resolvedDestination,
        string localPath,
        string cleanFileName,
        CancellationToken token)
    {
        var hasCustomEndpoint = !IsLocalLoopbackEndPoint(EndPoint);
        Exception? aria2Error = null;

        if (hasCustomEndpoint || !FallbackToDirectHttp)
        {
            try
            {
                // Avoid passing iOS container sandbox paths to remote Aria2 instances.
                var remoteDir = string.IsNullOrWhiteSpace(RemoteDirectory) ? null : RemoteDirectory.Trim();
                var options = BuildAria2Options(remoteDir, cleanFileName);
                await ExecuteAria2DownloadAsync(notifier, resolvedDestination, options, token);

                if (File.Exists(localPath))
                {
                    notifier.Completed();
                    return;
                }
            }
            catch (Exception ex) when (FallbackToDirectHttp)
            {
                aria2Error = ex;
            }
        }

        if (!FallbackToDirectHttp && aria2Error is not null)
            throw aria2Error;

        if (!FallbackToDirectHttp)
        {
            if (File.Exists(localPath))
            {
                notifier.Completed();
                return;
            }

            throw new FileNotFoundException(
                "Remote Aria2 completed, but the iOS app sandbox requires local file staging.",
                localPath);
        }

        await DownloadDirectAsync(notifier, resolvedDestination, localPath, token);
        notifier.Completed();
    }

    private Dictionary<string, string> BuildAria2Options(string? directory, string outputName)
    {
        var dictionary = new Dictionary<string, string>
        {
            ["out"] = outputName
        };
        if (!string.IsNullOrWhiteSpace(directory))
            dictionary["dir"] = directory;
        if (!string.IsNullOrWhiteSpace(UserAgent))
            dictionary["user-agent"] = UserAgent;
        if (!string.IsNullOrWhiteSpace(Referrer))
            dictionary["referer"] = Referrer;
        return dictionary;
    }

    private async Task ExecuteAria2DownloadAsync(
        IProgressNotifier notifier,
        string uri,
        Dictionary<string, string> options,
        CancellationToken token)
    {
        var result = await AddUriAsync([uri], options, null, Secret, token);
        var gid = result.Result;
        if (string.IsNullOrWhiteSpace(gid))
            throw new InvalidOperationException("Aria2 did not return a valid task GID.");

        while (true)
        {
            token.ThrowIfCancellationRequested();
            await Task.Delay(500, token);
            var tell = (await GetTellStatusAsync(gid, Secret, token)).Result;
            switch (tell.Status)
            {
                case TellState.Active or TellState.Waiting:
                    if (tell.TotalLength > 0)
                        notifier.ProgressChanged(tell.CompletedLength * 100.0 / tell.TotalLength);
                    break;
                case TellState.Complete:
                    notifier.ProgressChanged(100);
                    return;
                case TellState.Error or TellState.Removed or TellState.Stopped:
                    throw new InvalidOperationException($"Aria2 task failed with state: {tell.Status}");
                default:
                    break;
            }
        }
    }

    private async Task DownloadDirectAsync(
        IProgressNotifier notifier,
        string uri,
        string destination,
        CancellationToken token)
    {
        var directory = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(directory))
            directory = ResolveTempDirectory();
        _ = Directory.CreateDirectory(directory);

        var stagingDirectory = ResolveTempDirectory();
        _ = Directory.CreateDirectory(stagingDirectory);
        var tempFile = Path.Combine(stagingDirectory, $"{Guid.NewGuid():N}.tmp");

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (!string.IsNullOrWhiteSpace(UserAgent))
                _ = request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            if (!string.IsNullOrWhiteSpace(Referrer))
                _ = request.Headers.TryAddWithoutValidation("Referer", Referrer);

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            _ = response.EnsureSuccessStatusCode();

            var totalLength = response.Content.Headers.ContentLength ?? -1L;
            await using var sourceStream = await response.Content.ReadAsStreamAsync(token);
            await using (var destinationStream = new FileStream(
                             tempFile,
                             FileMode.Create,
                             FileAccess.Write,
                             FileShare.None,
                             bufferSize: 65536,
                             useAsync: true))
            {
                var buffer = new byte[65536];
                long totalRead = 0;
                int bytesRead;
                while ((bytesRead = await sourceStream.ReadAsync(buffer, token)) > 0)
                {
                    await destinationStream.WriteAsync(buffer.AsMemory(0, bytesRead), token);
                    totalRead += bytesRead;
                    if (totalLength > 0)
                        notifier.ProgressChanged(totalRead * 100.0 / totalLength);
                }
            }

            File.Move(tempFile, destination, overwrite: true);
            notifier.ProgressChanged(100);
        }
        finally
        {
            if (File.Exists(tempFile))
                try
                {
                    File.Delete(tempFile);
                }
                catch
                {
                    // ignored
                }
        }
    }

    private static string ResolveSandboxDestination(string destination, string uri)
    {
        if (!string.IsNullOrWhiteSpace(destination))
        {
            var fullPath = Path.GetFullPath(destination);
            var parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(parent))
                _ = Directory.CreateDirectory(parent);
            return fullPath;
        }

        var tempDir = ResolveTempDirectory();
        _ = Directory.CreateDirectory(tempDir);
        return Path.Combine(tempDir, DeriveFileName(destination, uri));
    }

    private static string ResolveTempDirectory() =>
        !string.IsNullOrWhiteSpace(ExtensionsHostBase.TempDirectory)
            ? ExtensionsHostBase.TempDirectory
            : Path.GetTempPath();

    private static string DeriveFileName(string destination, string uri)
    {
        var fileName = Path.GetFileName(destination);
        if (!string.IsNullOrWhiteSpace(fileName)
            && !string.Equals(fileName, "source", StringComparison.OrdinalIgnoreCase)
            && Path.HasExtension(fileName))
            return fileName;

        if (Uri.TryCreate(uri, UriKind.Absolute, out var parsedUri))
        {
            var segment = Path.GetFileName(parsedUri.AbsolutePath);
            if (!string.IsNullOrWhiteSpace(segment) && Path.HasExtension(segment))
                return segment;
        }

        return string.IsNullOrWhiteSpace(fileName) ? "download.bin" : fileName;
    }

    private static bool IsLocalLoopbackEndPoint(string endPoint)
    {
        if (!Uri.TryCreate(endPoint, UriKind.Absolute, out var uri))
            return false;

        return uri.IsLoopback
               || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
               || IPAddress.TryParse(uri.Host, out var ip) && IPAddress.IsLoopback(ip);
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        _httpClient.Dispose();
    }

    private async Task<ResultCode<T>> RequestAsync<T>(
        string method,
        string? secret,
        CancellationToken token,
        params IEnumerable<object?> parameters)
    {
        var effectiveParameters = !string.IsNullOrWhiteSpace(secret)
            ? parameters.Prepend($"token:{secret}")
            : parameters;

        var request = new Aria2Request(
            "pixevalExtensionAria2",
            "2.0",
            method,
            effectiveParameters.Where(t => t is not null).ToList()!
        );

        var jsonRequest = JsonSerializer.Serialize(request, typeof(Aria2Request), Aria2RequestContext.Default);
        using var content = new StringContent(jsonRequest, Encoding.UTF8, "application/json");
        using var pos = await _httpClient.PostAsync($"{EndPoint}/jsonrpc", content, token);
        if (!pos.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"{pos.StatusCode} {pos.ReasonPhrase} {await pos.Content.ReadAsStringAsync(token)}");
        var result = await pos.Content.ReadAsStringAsync(token);
        return (ResultCode<T>) JsonSerializer.Deserialize(result, typeof(ResultCode<T>), Aria2RequestContext.Default)!;
    }

    /// <summary>
    /// 添加下载链接
    /// </summary>
    public Task<ResultCode<string>> AddUriAsync(
        IEnumerable<string> uris,
        IDictionary<string, string> options,
        int? location = null,
        string? secret = null,
        CancellationToken token = default) =>
        RequestAsync<string>(
            "aria2.addUri",
            secret,
            token,
            uris.ToList(),
            options,
            location);

    /// <summary>
    /// 获取任务状态
    /// </summary>
    public Task<ResultCode<FileDownloadTell>> GetTellStatusAsync(
        string gid,
        string? secret = null,
        CancellationToken token = default) =>
        RequestAsync<FileDownloadTell>("aria2.tellStatus", secret, token, gid);

    /// <summary>
    /// 添加 Metalink 下载
    /// </summary>
    public async Task<ResultCode<List<string>>> AddMetalinkAsync(
        string metalinkPath,
        IDictionary<string, string> options,
        int? location = null,
        string? secret = null,
        CancellationToken token = default)
    {
        if (!File.Exists(metalinkPath))
            throw new FileNotFoundException("Metalink file was not found.", metalinkPath);

        return await RequestAsync<List<string>>(
            "aria2.addMetalink",
            secret,
            token,
            Convert.ToBase64String(await File.ReadAllBytesAsync(metalinkPath, token)),
            options,
            location);
    }

    public Task<ResultCode<string>> PauseAllAsync(
        string? secret = null,
        CancellationToken token = default) =>
        RequestAsync<string>("aria2.pauseAll", secret, token);

    public Task<ResultCode<string>> PauseAsync(
        string gid,
        string? secret = null,
        CancellationToken token = default) =>
        RequestAsync<string>("aria2.pause", secret, token, gid);

    public Task<ResultCode<string>> ChangeGlobalOptionAsync(
        Dictionary<string, string> keyValues,
        string? secret = null,
        CancellationToken token = default) =>
        RequestAsync<string>("aria2.changeGlobalOption", secret, token, keyValues);

    public Task<ResultCode<string>> ChangeGlobalOptionAsync(
        string type,
        string value,
        string? secret = null,
        CancellationToken token = default) =>
        ChangeGlobalOptionAsync(
            new Dictionary<string, string>
            {
                [type] = value,
            },
            secret,
            token);

    public async Task<bool> ChangeGlobalOptionsAsync(
        Dictionary<string, string> keyValues,
        string? secret = null,
        CancellationToken token = default)
    {
        var allSucceeded = true;
        foreach (var value in keyValues)
            if (await ChangeGlobalOptionAsync(value.Key, value.Value, secret, token) is not { Result: "OK" })
                allSucceeded = false;
        return allSucceeded;
    }

    public async Task<ResultCode<string>> AddTorrentAsync(
        string torrentPath,
        IDictionary<string, object> options,
        int? location = null,
        string? secret = null,
        CancellationToken token = default)
    {
        if (!File.Exists(torrentPath))
            throw new FileNotFoundException("Torrent file was not found.", torrentPath);

        return await RequestAsync<string>(
            "aria2.addTorrent",
            secret,
            token,
            Convert.ToBase64String(await File.ReadAllBytesAsync(torrentPath, token)),
            new List<string>(),
            options,
            location);
    }

    public Task<ResultCode<string>> UnpauseAllAsync(
        string? secret = null,
        CancellationToken token = default) =>
        RequestAsync<string>("aria2.unpauseAll", secret, token);

    public Task<ResultCode<string>> UnpauseAsync(
        string gid,
        string? secret = null,
        CancellationToken token = default) =>
        RequestAsync<string>("aria2.unpause", secret, token, gid);

    public Task<ResultCode<object>> GetTellOptionAsync(
        string gid,
        string? secret = null,
        CancellationToken token = default) =>
        RequestAsync<object>("aria2.getOption", secret, token, gid);

    public Task<ResultCode<object>> GetAllTellStatusAsync(
        string? secret = null,
        CancellationToken token = default) =>
        RequestAsync<object>("aria2.getGlobalStat", secret, token);

    public Task<ResultCode<T>> MultiCallRequestAsync<T>(
        string? secret = null,
        CancellationToken token = default,
        params IEnumerable<IReadOnlyList<object>> args)
    {
        var request = args.Select(item => new MultiCallRequest((string) item[0], item.Skip(1)));
        return RequestAsync<T>("system.multicall", secret, token, request);
    }

    public Task<ResultCode<List<FileDownloadTell>>> GetWaitingTaskAsync(
        int offset = 0,
        int pageSize = 1000,
        string? secret = null,
        CancellationToken token = default) =>
        RequestAsync<List<FileDownloadTell>>(
            "aria2.tellWaiting",
            secret,
            token,
            offset,
            pageSize);

    public Task<ResultCode<List<FileDownloadTell>>> GetStoppedTaskAsync(
        int offset = 0,
        int pageSize = 1000,
        string? secret = null,
        CancellationToken token = default) =>
        RequestAsync<List<FileDownloadTell>>(
            "aria2.tellStopped",
            secret,
            token,
            offset,
            pageSize);

    public async Task<ResultCode<List<FileDownloadTell>>?> GetAllTaskAsync(
        string? secret = null,
        CancellationToken token = default) =>
        await MultiCallRequestAsync<List<FileDownloadTell>>(
            secret,
            token,
            ["aria2.tellStopped", 0, 1000],
            ["aria2.tellWaiting", 0, 1000],
            ["aria2.tellActive"]);

    public Task<ResultCode<string>> RemoveTaskAsync(
        string gid,
        string? secret = null,
        CancellationToken token = default) =>
        RequestAsync<string>("aria2.remove", secret, token, gid);

    public Task<ResultCode<string>> RemoveDownloadResultAsync(
        string gid,
        string? secret = null,
        CancellationToken token = default) =>
        RequestAsync<string>("aria2.removeDownloadResult", secret, token, gid);

    public Task<ResultCode<string>> RemoveAllDownloadResultAsync(
        string? secret = null,
        CancellationToken token = default) =>
        RequestAsync<string>("aria2.purgeDownloadResult", secret, token);

    public Task<ResultCode<List<object>>> GetFilesAsync(
        string gid,
        string? secret = null,
        CancellationToken token = default) =>
        RequestAsync<List<object>>("aria2.getFiles", secret, token, gid);

    public Task<ResultCode<string>> ChangeTellOptionAsync(
        string gid,
        Dictionary<string, object> values,
        string? secret = null,
        CancellationToken token = default) =>
        RequestAsync<string>("aria2.changeOption", secret, token, gid, values);

    public Task<ResultCode<List<object>>> GetBittorrentPeersAsync(
        string gid,
        string? secret = null,
        CancellationToken token = default) =>
        RequestAsync<List<object>>("aria2.getPeers", secret, token, gid);
}
