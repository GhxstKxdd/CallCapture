using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CallCapture;

/// <summary>Minimal Google Drive integration for an installed Windows app. Uses OAuth PKCE and drive.file.</summary>
internal sealed class GoogleDriveService
{
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string ApiBase = "https://www.googleapis.com/drive/v3";
    private const string DriveFileScope = "https://www.googleapis.com/auth/drive.file";
    // Desktop OAuth clients are public clients; the client ID is expected to ship with the application.
    private const string DefaultClientId = "290878416322-u3fqanh5m962nncpm36dbi8amtqfag2u.apps.googleusercontent.com";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _tokenPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CallCapture", "google-token.bin");
    private readonly string _folderIdPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CallCapture", "google-folder-id.bin");
    private readonly string _clientSecretPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CallCapture", "google-client-secret.bin");
    private readonly string _clientIdPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CallCapture", "google-oauth-client-id.txt");
    private readonly string _clientId;
    private TokenData? _token;
    private string? _clientSecret;
    private string? _folderId;
    private string? _folderName;
    private bool _isSharedDrive;

    public string? DestinationName => _folderName;
    public bool IsSharedDriveDestination => _isSharedDrive;
    public bool HasClientSecret => !string.IsNullOrWhiteSpace(_clientSecret);
    public bool IsConnected => _token is not null && !string.IsNullOrWhiteSpace(_folderId);

    public GoogleDriveService()
    {
        var configuredClientId = Environment.GetEnvironmentVariable("CALLCAPTURE_GOOGLE_CLIENT_ID");
        var assemblyClientId = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(x => x.Key == "CallCapture.GoogleOAuthClientId")?.Value;
        var localClientId = File.Exists(_clientIdPath) ? File.ReadAllText(_clientIdPath).Trim() : null;
        _clientId = !string.IsNullOrWhiteSpace(configuredClientId) ? configuredClientId :
            !string.IsNullOrWhiteSpace(assemblyClientId) ? assemblyClientId :
            !string.IsNullOrWhiteSpace(localClientId) ? localClientId : DefaultClientId;
        LoadProtectedState();
    }

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_clientId))
            throw new InvalidOperationException($"Google sign-in needs a desktop OAuth Client ID. Save the ID in this file and restart CallCapture:\n{_clientIdPath}");
        if (!HasClientSecret)
            throw new InvalidOperationException("Import the OAuth client JSON file from Google Cloud before connecting.");

        using var listener = new HttpListener();
        var port = GetAvailablePort();
        var redirectUri = $"http://127.0.0.1:{port}/";
        listener.Prefixes.Add(redirectUri);
        listener.Start();

        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Base64Url(RandomNumberGenerator.GetBytes(24));
        var query = new Dictionary<string, string>
        {
            ["client_id"] = _clientId,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["scope"] = DriveFileScope,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["state"] = state,
            ["access_type"] = "offline",
            ["prompt"] = "select_account consent",
            ["trigger_onepick"] = "true",
            ["allow_folder_selection"] = "true",
            ["mimetypes"] = "application/vnd.google-apps.folder"
        };
        var authorizationUrl = "https://accounts.google.com/o/oauth2/v2/auth?" + string.Join("&", query.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
        Process.Start(new ProcessStartInfo(authorizationUrl) { UseShellExecute = true });

        var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromMinutes(3), cancellationToken);
        var response = context.Response;
        var code = context.Request.QueryString["code"];
        var returnedState = context.Request.QueryString["state"];
        var error = context.Request.QueryString["error"];
        var pickedFolderId = context.Request.QueryString["picked_file_ids"]?.Split(',', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        var page = error is null && !string.IsNullOrEmpty(code) && !string.IsNullOrWhiteSpace(pickedFolderId)
            ? "<html><body style='font-family:Segoe UI;text-align:center;margin-top:12%'><h2>Google Drive connected</h2><p>You can return to CallCapture.</p></body></html>"
            : "<html><body style='font-family:Segoe UI;text-align:center;margin-top:12%'><h2>Google sign-in was not completed</h2><p>You can close this tab and return to CallCapture.</p></body></html>";
        var body = Encoding.UTF8.GetBytes(page);
        response.ContentType = "text/html; charset=utf-8";
        response.ContentLength64 = body.Length;
        await response.OutputStream.WriteAsync(body, cancellationToken);
        response.Close();

        if (error is not null) throw new InvalidOperationException("Google sign-in was cancelled or denied.");
        if (!string.Equals(state, returnedState, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(code))
            throw new InvalidOperationException("Google sign-in returned an invalid response. Please try again.");
        if (string.IsNullOrWhiteSpace(pickedFolderId))
            throw new InvalidOperationException("Choose a destination folder in Google Drive to finish linking CallCapture. For the company folder, select it from the company Shared Drive.");

        using var tokenResponse = await Http.PostAsync(TokenUrl, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = _clientId,
            ["client_secret"] = _clientSecret!,
            ["code"] = code,
            ["code_verifier"] = verifier,
            ["redirect_uri"] = redirectUri,
            ["grant_type"] = "authorization_code"
        }), cancellationToken);
        var tokenJson = await tokenResponse.Content.ReadAsStringAsync(cancellationToken);
        if (!tokenResponse.IsSuccessStatusCode) throw new InvalidOperationException($"Google token exchange failed ({(int)tokenResponse.StatusCode}). {ReadApiError(tokenJson)}");
        using var parsedToken = JsonDocument.Parse(tokenJson);
        var root = parsedToken.RootElement;
        var refreshToken = root.TryGetProperty("refresh_token", out var refresh) ? refresh.GetString() : null;
        if (string.IsNullOrWhiteSpace(refreshToken)) throw new InvalidOperationException("Google did not return offline access. Disconnect this app in Google Account permissions and try connecting again.");
        var accessToken = root.GetProperty("access_token").GetString()!;
        var expiresIn = root.GetProperty("expires_in").GetInt32();
        _token = new TokenData(accessToken, refreshToken, DateTimeOffset.UtcNow.AddSeconds(expiresIn - 60));
        await SaveProtectedAsync(_tokenPath, _token, cancellationToken);
        await LoadDestinationAsync(pickedFolderId, cancellationToken);
    }

    public async Task UploadRecordingAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException("The recording to upload was not found.", filePath);
        var token = await GetAccessTokenAsync(cancellationToken);
        var folderId = _folderId ?? throw new InvalidOperationException("Choose a Google Drive destination folder before uploading.");

        // Avoid duplicate uploads when an offline retry follows an ambiguous network response.
        var name = Path.GetFileName(filePath);
        var q = $"name = '{EscapeDriveQuery(name)}' and '{EscapeDriveQuery(folderId)}' in parents and trashed = false";
        using (var findRequest = new HttpRequestMessage(HttpMethod.Get, $"{ApiBase}/files?q={Uri.EscapeDataString(q)}&fields=files(id)&pageSize=1&supportsAllDrives=true&includeItemsFromAllDrives=true"))
        {
            findRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            using var find = await Http.SendAsync(findRequest, cancellationToken);
            var result = await find.Content.ReadAsStringAsync(cancellationToken);
            await EnsureSuccessAsync(find, result, "Check for an existing Drive recording");
            using var doc = JsonDocument.Parse(result);
            if (doc.RootElement.GetProperty("files").GetArrayLength() > 0) return;
        }

        var boundary = "CallCapture_" + Guid.NewGuid().ToString("N");
        using var multipart = new MultipartContent("related", boundary);
        var metadata = new StringContent(JsonSerializer.Serialize(new { name, parents = new[] { folderId } }), Encoding.UTF8, "application/json");
        multipart.Add(metadata);
        var stream = File.OpenRead(filePath);
        var media = new StreamContent(stream);
        media.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/mpeg");
        multipart.Add(media);
        using var uploadRequest = new HttpRequestMessage(HttpMethod.Post, "https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart&fields=id,name&supportsAllDrives=true") { Content = multipart };
        uploadRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var upload = await Http.SendAsync(uploadRequest, cancellationToken);
        var uploadJson = await upload.Content.ReadAsStringAsync(cancellationToken);
        await EnsureSuccessAsync(upload, uploadJson, "Upload recording to Google Drive");
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (_token is not null)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/revoke")
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = _token.RefreshToken })
                };
                using var response = await Http.SendAsync(request, cancellationToken);
            }
            catch { /* Removing local credentials remains available while offline. */ }
        }
        _token = null;
        _folderId = null;
        _folderName = null;
        _isSharedDrive = false;
        if (File.Exists(_tokenPath)) File.Delete(_tokenPath);
        if (File.Exists(_folderIdPath)) File.Delete(_folderIdPath);
    }

    public async Task ImportClientJsonAsync(string jsonPath, CancellationToken cancellationToken = default)
    {
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(jsonPath, cancellationToken));
        var root = doc.RootElement;
        var client = root.TryGetProperty("installed", out var installed) ? installed :
            root.TryGetProperty("web", out var web) ? web : root;
        var id = client.TryGetProperty("client_id", out var idElement) ? idElement.GetString() : null;
        var secret = client.TryGetProperty("client_secret", out var secretElement) ? secretElement.GetString() : null;
        if (!string.Equals(id, _clientId, StringComparison.Ordinal))
            throw new InvalidOperationException("That JSON file belongs to a different OAuth client. Download the JSON for the Client ID configured in CallCapture.");
        if (string.IsNullOrWhiteSpace(secret))
            throw new InvalidOperationException("The selected JSON file has no client_secret. Download the OAuth client JSON from Google Cloud Console.");
        _clientSecret = secret;
        await SaveProtectedAsync(_clientSecretPath, _clientSecret, cancellationToken);
    }

    private async Task LoadDestinationAsync(string folderId, CancellationToken cancellationToken)
    {
        var token = await GetAccessTokenAsync(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{ApiBase}/files/{Uri.EscapeDataString(folderId)}?fields=id,name,mimeType,driveId&supportsAllDrives=true");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await Http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        await EnsureSuccessAsync(response, text, "Read selected Google Drive folder");
        using var doc = JsonDocument.Parse(text);
        var folder = doc.RootElement;
        if (folder.GetProperty("mimeType").GetString() != "application/vnd.google-apps.folder")
            throw new InvalidOperationException("Select a folder as the CallCapture destination.");
        _folderId = folder.GetProperty("id").GetString();
        _folderName = folder.GetProperty("name").GetString() ?? "Selected Google Drive folder";
        _isSharedDrive = folder.TryGetProperty("driveId", out var driveId) && !string.IsNullOrWhiteSpace(driveId.GetString());
        await SaveProtectedAsync(_folderIdPath, new DestinationData(_folderId, _folderName, _isSharedDrive), cancellationToken);
    }

    private async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        if (_token is null) throw new InvalidOperationException("Connect a Google account before uploading recordings.");
        if (_token.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1)) return _token.AccessToken;
        using var response = await Http.PostAsync(TokenUrl, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = _clientId,
            ["client_secret"] = _clientSecret ?? "",
            ["refresh_token"] = _token.RefreshToken,
            ["grant_type"] = "refresh_token"
        }), cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            _token = null;
            _folderId = null;
            _folderName = null;
            _isSharedDrive = false;
            if (File.Exists(_tokenPath)) File.Delete(_tokenPath);
            throw new InvalidOperationException("Google sign-in expired or was revoked. Connect the account again. " + ReadApiError(text));
        }
        using var doc = JsonDocument.Parse(text);
        _token = _token with { AccessToken = doc.RootElement.GetProperty("access_token").GetString()!, ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(doc.RootElement.GetProperty("expires_in").GetInt32() - 60) };
        await SaveProtectedAsync(_tokenPath, _token, cancellationToken);
        return _token.AccessToken;
    }

    private void LoadProtectedState()
    {
        try
        {
            _token = LoadProtected<TokenData>(_tokenPath);
            _clientSecret = LoadProtected<string>(_clientSecretPath);
            var destination = LoadProtected<DestinationData>(_folderIdPath);
            _folderId = destination?.Id;
            _folderName = destination?.Name;
            _isSharedDrive = destination?.IsSharedDrive ?? false;
        }
        catch { _token = null; _clientSecret = null; _folderId = null; _folderName = null; _isSharedDrive = false; }
    }

    private async Task SaveProtectedAsync<T>(string path, T value, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var json = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        var protectedBytes = ProtectedData.Protect(json, null, DataProtectionScope.CurrentUser);
        await File.WriteAllBytesAsync(path, protectedBytes, cancellationToken);
    }

    private T? LoadProtected<T>(string path)
    {
        if (!File.Exists(path)) return default;
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<T>(bytes, JsonOptions);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string body, string operation)
    {
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"{operation} failed ({(int)response.StatusCode}). {ReadApiError(body)}");
        await Task.CompletedTask;
    }

    private static string ReadApiError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.GetProperty("error").GetProperty("message").GetString() ?? "Google returned an error.";
        }
        catch { return string.IsNullOrWhiteSpace(body) ? "Google returned an error." : body; }
    }

    private static int GetAvailablePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string Base64Url(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static string EscapeDriveQuery(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal);
    private sealed record TokenData(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt);
    private sealed record DestinationData(string? Id, string? Name, bool IsSharedDrive);
}

