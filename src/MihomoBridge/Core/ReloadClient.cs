using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;

namespace MihomoBridge.Core;

public sealed record ReloadResult(int StatusCode, bool Success, string Message, long ElapsedMs);

public sealed class ReloadClient
{
    private const int MaxAttempts = 5;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Hot-reloads the kernel config. Right after OpenClash restarts the API may not be
    /// listening yet, so connection failures and 5xx responses are retried for a few
    /// seconds before giving up (config errors 400 and auth errors 401 fail fast).
    /// </summary>
    public async Task<ReloadResult> ReloadAsync(string host, int port, string? secret, string targetPath, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var sw = Stopwatch.StartNew();
        ReloadResult last = new(0, false, "reload not attempted", 0);

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            last = await AttemptAsync(http, host, port, secret, targetPath, ct);
            if (last.Success || !IsTransient(last.StatusCode))
            {
                return last with { ElapsedMs = sw.ElapsedMilliseconds };
            }

            if (attempt < MaxAttempts)
            {
                StatusWriter.Log("WARN",
                    $"reload attempt {attempt}/{MaxAttempts} failed ({last.Message}), retry in {RetryDelay.TotalSeconds:0}s");
                try
                {
                    await Task.Delay(RetryDelay, ct);
                }
                catch (TaskCanceledException)
                {
                    break;
                }
            }
        }

        return last with { ElapsedMs = sw.ElapsedMilliseconds };
    }

    private static bool IsTransient(int statusCode) => statusCode == 0 || statusCode >= 500;

    private static async Task<ReloadResult> AttemptAsync(
        HttpClient http, string host, int port, string? secret, string targetPath, CancellationToken ct)
    {
        var url = $"http://{host}:{port}/configs?force=true";
        using var req = new HttpRequestMessage(HttpMethod.Put, url);
        if (!string.IsNullOrWhiteSpace(secret))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        req.Content = new StringContent($"{{\"path\":\"{EscapeJson(targetPath)}\"}}", Encoding.UTF8, "application/json");

        var sw = Stopwatch.StartNew();
        try
        {
            using var resp = await http.SendAsync(req, ct);
            sw.Stop();
            var body = await resp.Content.ReadAsStringAsync(ct);
            var code = (int)resp.StatusCode;
            var success = code == 204;
            var message = code switch
            {
                204 => "reload status: 204",
                400 => $"reload status: 400 (config error): {body.Trim()}",
                401 => "reload status: 401 (auth error)",
                _ => $"reload status: {code}: {body.Trim()}"
            };
            return new ReloadResult(code, success, message, sw.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            sw.Stop();
            return new ReloadResult(0, false, $"reload request failed: {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    private static string EscapeJson(string s)
    {
        return s.Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("\"", "\\\"", StringComparison.Ordinal);
    }
}
