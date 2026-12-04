using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BrutalForge.Editor;

/// <summary>
/// Uploads Android App Bundles to Google Play through the Google Play Developer API (androidpublisher v3), as a release on a
/// testing or production track. It signs in with a Google Cloud service account that the Play Console has invited with
/// release permissions. The account's JSON key is kept per Windows user (<see cref="KeyPath"/>), never in the project.
/// </summary>
public static class GooglePlayPublisher
{
    private const string Api = "https://androidpublisher.googleapis.com/androidpublisher/v3/applications/";
    private const string UploadApi = "https://androidpublisher.googleapis.com/upload/androidpublisher/v3/applications/";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(60) };

    /// <summary>Environment variable with a service account key file that overrides the stored key (build machines).</summary>
    public const string KeyVariable = "GOOGLE_PLAY_SERVICE_ACCOUNT_JSON";

    /// <summary>Where a game's service account key is stored for this Windows user.</summary>
    public static string KeyPath(string projectId) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "BrutalForge", "GooglePlay", projectId, "service-account.json");

    /// <summary>The key to use: <see cref="KeyVariable"/> when set, otherwise the stored key, or null.</summary>
    public static string? FindKey(string projectId)
    {
        if (Environment.GetEnvironmentVariable(KeyVariable) is { Length: > 0 } custom && File.Exists(custom)) return custom;
        var stored = KeyPath(projectId);
        return File.Exists(stored) ? stored : null;
    }

    /// <summary>Checks <paramref name="source"/> is a service account key, then copies it to <see cref="KeyPath"/>. Returns its email.</summary>
    public static string StoreKey(string projectId, string source)
    {
        var key = ReadKey(source);
        var target = KeyPath(projectId);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target, overwrite: true);
        return key.Email;
    }

    private sealed record ServiceAccount(string Email, string PrivateKey, string TokenUri);

    private static ServiceAccount ReadKey(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        string Text(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        if (Text("type") != "service_account" || Text("client_email").Length == 0 || Text("private_key").Length == 0)
            throw new InvalidDataException("This is not a Google Cloud service account key (JSON with type \"service_account\").");
        return new(Text("client_email"), Text("private_key"), Text("token_uri") is { Length: > 0 } uri ? uri : "https://oauth2.googleapis.com/token");
    }

    // OAuth 2.0 for service accounts: a JWT signed with the account's key is exchanged for an access token.
    private static async Task<string> AccessToken(string keyPath, CancellationToken token)
    {
        var key = ReadKey(keyPath);
        static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var header = Base64Url(Encoding.UTF8.GetBytes("""{"alg":"RS256","typ":"JWT"}"""));
        var claims = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["iss"] = key.Email, ["scope"] = "https://www.googleapis.com/auth/androidpublisher", ["aud"] = key.TokenUri, ["iat"] = now, ["exp"] = now + 3600
        }));
        using var rsa = RSA.Create();
        rsa.ImportFromPem(key.PrivateKey);
        var signature = Base64Url(rsa.SignData(Encoding.ASCII.GetBytes(header + "." + claims), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        using var response = await Http.PostAsync(key.TokenUri, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer", ["assertion"] = header + "." + claims + "." + signature
        }), token);
        var body = await response.Content.ReadAsStringAsync(token);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Google sign-in for {key.Email} failed ({(int)response.StatusCode}): {Message(body)}");
        return JsonNode.Parse(body)!["access_token"]!.GetValue<string>();
    }

    private static async Task<JsonNode?> Send(HttpMethod method, string url, string accessToken, HttpContent? content, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http.SendAsync(request, token);
        var body = await response.Content.ReadAsStringAsync(token);
        if (!response.IsSuccessStatusCode)
            throw new GooglePlayException((int)response.StatusCode, Message(body));
        return body.Length == 0 ? null : JsonNode.Parse(body);
    }

    private static string Message(string body)
    {
        try { return JsonNode.Parse(body)?["error"]?["message"]?.GetValue<string>() ?? JsonNode.Parse(body)?["error_description"]?.GetValue<string>() ?? body; }
        catch (JsonException) { return body; }
    }

    /// <summary>An error the Google Play Developer API returned.</summary>
    public sealed class GooglePlayException(int status, string message) : Exception($"Google Play ({status}): {message}")
    {
        /// <summary>HTTP status code.</summary>
        public int Status { get; } = status;
    }

    // Every change happens in an "edit": opened, changed, then committed (or deleted to discard it).
    private static async Task<string> OpenEdit(string package, string accessToken, CancellationToken token)
        => (await Send(HttpMethod.Post, Api + package + "/edits", accessToken, Json(new JsonObject()), token))!["id"]!.GetValue<string>();

    private static StringContent Json(JsonNode node) => new(node.ToJsonString(), Encoding.UTF8, "application/json");

    /// <summary>The highest version code Google Play has for <paramref name="package"/> (bundles and APKs), or 0.</summary>
    public static async Task<long> HighestVersionCode(string keyPath, string package, CancellationToken token = default)
    {
        var access = await AccessToken(keyPath, token);
        var edit = await OpenEdit(package, access, token);
        try
        {
            long highest = 0;
            foreach (var kind in new[] { "bundles", "apks" })
                if ((await Send(HttpMethod.Get, $"{Api}{package}/edits/{edit}/{kind}", access, null, token))?[kind] is JsonArray items)
                    foreach (var item in items)
                        highest = Math.Max(highest, item?["versionCode"]?.GetValue<long>() ?? 0);
            return highest;
        }
        finally
        {
            try { await Send(HttpMethod.Delete, $"{Api}{package}/edits/{edit}", access, null, CancellationToken.None); }
            catch (Exception error) when (error is GooglePlayException or HttpRequestException) { }
        }
    }

    /// <summary>
    /// Uploads <paramref name="bundle"/> and releases it on <paramref name="track"/> (for example "alpha" for closed testing,
    /// "internal" or "production"). <paramref name="nativeSymbols"/> (a native debug symbols .zip) is attached when given.
    /// The release is named <paramref name="releaseName"/>, or its version code. Returns a summary line.
    /// </summary>
    public static async Task<string> UploadAsync(string keyPath, string package, string track, string bundle, string? nativeSymbols,
        string? releaseName = null, Action<string>? log = null, CancellationToken token = default)
    {
        var access = await AccessToken(keyPath, token);
        var edit = await OpenEdit(package, access, token);
        var committed = false;
        try
        {
            log?.Invoke($"Uploading {Path.GetFileName(bundle)} ({new FileInfo(bundle).Length / (1024 * 1024)} MB) to Google Play...");
            await using var stream = File.OpenRead(bundle);
            var content = new StreamContent(stream);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            var uploaded = await Send(HttpMethod.Post, $"{UploadApi}{package}/edits/{edit}/bundles?uploadType=media", access, content, token);
            var versionCode = uploaded!["versionCode"]!.GetValue<long>();
            string? symbolsWarning = null;
            if (nativeSymbols != null && File.Exists(nativeSymbols))
            {
                // Symbols only make crash reports readable: a rejected file is reported, not a reason to hold the release.
                log?.Invoke("Uploading native debug symbols...");
                try
                {
                    await using var symbols = File.OpenRead(nativeSymbols);
                    var symbolContent = new StreamContent(symbols);
                    symbolContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    await Send(HttpMethod.Post, $"{UploadApi}{package}/edits/{edit}/apks/{versionCode}/deobfuscationFiles/nativeCode?uploadType=media", access, symbolContent, token);
                }
                catch (GooglePlayException error)
                {
                    symbolsWarning = $" Native debug symbols were not accepted ({error.Message}); attach {Path.GetFileName(nativeSymbols)} in the Play Console if you need them.";
                    log?.Invoke(symbolsWarning.Trim());
                }
            }
            log?.Invoke($"Releasing version {versionCode} on the '{track}' track...");
            async Task SetTrack(string status) => await Send(HttpMethod.Put, $"{Api}{package}/edits/{edit}/tracks/{track}", access, Json(new JsonObject
            {
                ["track"] = track,
                ["releases"] = new JsonArray(new JsonObject { ["name"] = releaseName ?? versionCode.ToString(System.Globalization.CultureInfo.InvariantCulture), ["versionCodes"] = new JsonArray(versionCode.ToString()), ["status"] = status })
            }), token);
            var status = "completed";
            await SetTrack(status);
            try { await Send(HttpMethod.Post, $"{Api}{package}/edits/{edit}:commit", access, null, token); }
            catch (GooglePlayException error) when (error.Message.Contains("draft", StringComparison.OrdinalIgnoreCase))
            {
                // Apps that have never been published only accept draft releases; finish those in the Play Console.
                status = "draft";
                await SetTrack(status);
                await Send(HttpMethod.Post, $"{Api}{package}/edits/{edit}:commit", access, null, token);
            }
            committed = true;
            return (status == "draft"
                ? $"Uploaded version {versionCode} to Google Play as a draft release on '{track}'. Roll it out in the Play Console."
                : $"Uploaded version {versionCode} to Google Play and released it on '{track}'.") + symbolsWarning;
        }
        finally
        {
            if (!committed)
                try { await Send(HttpMethod.Delete, $"{Api}{package}/edits/{edit}", access, null, CancellationToken.None); }
                catch (Exception error) when (error is GooglePlayException or HttpRequestException) { }
        }
    }
}
