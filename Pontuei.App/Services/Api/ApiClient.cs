using System.Collections;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using CommunityToolkit.Maui.Alerts;
using CommunityToolkit.Maui.Core;

using Pontuei.Shared.Dtos.Responses;

namespace Pontuei.App.Services.Api;

/// <summary>
/// Central wrapper around HttpClient for API calls.
/// Injects the access token, refreshes it transparently on 401 (once, shared by concurrent
/// requests) and handles errors in a standardized way.
/// </summary>
public class ApiClient
{
    private readonly HttpClient _http;

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// Serializes token refreshes: the API rotates refresh tokens, so two parallel refreshes with
    /// the same token would make the second one fail and log the user out.
    /// </summary>
    private static readonly SemaphoreSlim _refreshLock = new(1, 1);
    private static int _isRedirectingToLogin;

    public ApiClient(HttpClient http)
    {
        _http = http;
    }

    // ── Public Methods ─────────────────────────────────

    public Task<ApiResponse<T>> GetAsync<T>(string url)
        => SendAsync<T>(HttpMethod.Get, url);

    public Task<ApiResponse<T>> PostAsync<T>(string url, object? body = null, bool suppressToast = false)
        => SendAsync<T>(HttpMethod.Post, url, body, suppressToast);

    public Task<ApiResponse<T>> PatchAsync<T>(string url, object? body = null, bool suppressToast = false)
        => SendAsync<T>(HttpMethod.Patch, url, body, suppressToast);

    public Task<ApiResponse<T>> PutAsync<T>(string url, object? body = null, bool suppressToast = false)
        => SendAsync<T>(HttpMethod.Put, url, body, suppressToast);

    public Task<ApiResponse<T>> DeleteAsync<T>(string url)
        => SendAsync<T>(HttpMethod.Delete, url);

    /// <summary>
    /// Sends a multipart/form-data request (used for uploading transaction media).
    /// </summary>
    public Task<ApiResponse<T>> PostMultipartAsync<T>(string url, MultipartFormDataContent content)
        => SendMultipartAsync<T>(HttpMethod.Post, url, content);

    public Task<ApiResponse<T>> PutMultipartAsync<T>(string url, MultipartFormDataContent content)
        => SendMultipartAsync<T>(HttpMethod.Put, url, content);

    // ── Private Implementations ───────────────────────────────────────────

    private async Task<ApiResponse<T>> SendAsync<T>(HttpMethod method, string url, object? body = null, bool suppressToast = false)
    {
        string? json = body != null ? JsonSerializer.Serialize(body, _jsonOptions) : null;

        HttpRequestMessage BuildRequest()
        {
            HttpRequestMessage request = new(method, url);
            if (json != null)
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            return request;
        }

        return await ExecuteAsync<T>(BuildRequest, suppressToast, canRetry: true);
    }

    private Task<ApiResponse<T>> SendMultipartAsync<T>(HttpMethod method, string url, MultipartFormDataContent content)
    {
        // Multipart streams can't be re-sent after being consumed, so no automatic retry after a refresh.
        return ExecuteAsync<T>(() => new HttpRequestMessage(method, url) { Content = content }, suppressToast: false, canRetry: false);
    }

    /// <summary>
    /// Auth endpoints that don't use the access token (the caller is not logged in yet, or the
    /// refresh token itself is the credential). Every other route — including authenticated
    /// ones under auth/ such as verify-email, change-password and sessions/{id}/push-token —
    /// gets the Bearer token, and a 401 there goes through the normal refresh flow.
    /// </summary>
    private static readonly string[] AnonymousAuthRoutes =
    {
        "auth/login",            // also matches auth/login/google
        "auth/register",
        "auth/refresh",
        "auth/logout",
        "auth/forgot-password",
        "auth/verify-reset-code",
        "auth/reset-password",
    };

    private static bool IsAnonymousAuthRoute(Uri? uri)
    {
        string? path = uri?.OriginalString;
        if (string.IsNullOrEmpty(path))
            return false;

        int queryStart = path.IndexOf('?');
        if (queryStart >= 0)
            path = path[..queryStart];

        return AnonymousAuthRoutes.Any(route =>
            path.EndsWith(route, StringComparison.OrdinalIgnoreCase) ||
            path.Contains(route + "/", StringComparison.OrdinalIgnoreCase));
    }

    private async Task<ApiResponse<T>> ExecuteAsync<T>(Func<HttpRequestMessage> buildRequest, bool suppressToast, bool canRetry)
    {
        try
        {
            using HttpRequestMessage request = buildRequest();
            bool isAnonymous = IsAnonymousAuthRoute(request.RequestUri);

            string? tokenUsed = isAnonymous ? null : AuthService.AccessToken;
            if (!string.IsNullOrEmpty(tokenUsed))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenUsed);

            using HttpResponseMessage response = await _http.SendAsync(request);
            string responseBody = await response.Content.ReadAsStringAsync();

            if (response.StatusCode == HttpStatusCode.Unauthorized && !isAnonymous)
            {
                if (await TryRefreshAsync(tokenUsed))
                {
                    if (canRetry)
                        return await ExecuteAsync<T>(buildRequest, suppressToast, canRetry: false);

                    return Fail<T>(HttpStatusCode.Unauthorized, "Sua sessão foi renovada durante o envio. Tente novamente.", suppressToast);
                }

                await HandleUnauthorizedAsync();
                return ApiResponse<T>.Fail(HttpStatusCode.Unauthorized, "Sessão expirada. Faça login novamente.");
            }

            if (response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.NoContent || string.IsNullOrWhiteSpace(responseBody))
                    return ApiResponse<T>.Ok(default!);

                T? data = JsonSerializer.Deserialize<T>(responseBody, _jsonOptions);
                return ApiResponse<T>.Ok(data!);
            }

            string errorMessage = TryExtractErrorMessage(responseBody)
                ?? (response.StatusCode == HttpStatusCode.Unauthorized
                    ? "Usuário ou senha inválidos."
                    : $"Erro {(int)response.StatusCode}.");

            return Fail<T>(response.StatusCode, errorMessage, suppressToast);
        }
        catch (TaskCanceledException)
        {
            return Fail<T>(HttpStatusCode.RequestTimeout, "Tempo de resposta esgotado. Verifique sua conexão.", suppressToast);
        }
        catch (HttpRequestException)
        {
            return Fail<T>(HttpStatusCode.ServiceUnavailable, "Não foi possível conectar ao servidor. Verifique sua conexão.", suppressToast);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ApiClient] Unexpected error: {ex}");
            return Fail<T>(HttpStatusCode.InternalServerError, "Ocorreu um erro inesperado. Tente novamente mais tarde.", suppressToast);
        }
    }

    /// <summary>
    /// Refreshes the session once for all requests that got a 401 with the same access token.
    /// Returns <c>true</c> when a valid access token is available afterwards.
    /// </summary>
    private async Task<bool> TryRefreshAsync(string? tokenUsedByFailedRequest)
    {
        await _refreshLock.WaitAsync();
        try
        {
            // Another request already refreshed while this one was waiting.
            if (!string.IsNullOrEmpty(AuthService.AccessToken) && AuthService.AccessToken != tokenUsedByFailedRequest)
                return true;

            if (string.IsNullOrEmpty(AuthService.RefreshToken))
                return false;

            ApiResponse<LoginResponseDto> refreshResult = await new AuthApiService(this).RefreshTokenAsync();
            return refreshResult.IsSuccess;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private static ApiResponse<T> Fail<T>(HttpStatusCode code, string message, bool suppressToast)
    {
        if (!suppressToast)
            MainThread.BeginInvokeOnMainThread(async () => await Toast.Make(message, ToastDuration.Long, 14).Show());

        return ApiResponse<T>.Fail(code, message);
    }

    private static string? TryExtractErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);

            if (doc.RootElement.TryGetProperty("message", out JsonElement msg))
                return msg.GetString();

            if (doc.RootElement.TryGetProperty("errors", out JsonElement errors) && errors.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in errors.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Array && property.Value.GetArrayLength() > 0)
                        return property.Value[0].GetString();
                }
            }

            if (doc.RootElement.TryGetProperty("title", out JsonElement title))
                return title.GetString();
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Session is gone (refresh failed): clear it and go to the login screen once,
    /// even if several requests fail at the same time.
    /// </summary>
    private static async Task HandleUnauthorizedAsync()
    {
        if (Interlocked.Exchange(ref _isRedirectingToLogin, 1) == 1)
            return;

        try
        {
            await AuthService.LogoutAsync();

            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                await Toast.Make("Sua sessão expirou. Faça login novamente.", ToastDuration.Long, 14).Show();
                await Shell.Current.GoToAsync("//auth");
            });
        }
        finally
        {
            Interlocked.Exchange(ref _isRedirectingToLogin, 0);
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    /// <summary>
    /// Serializes an object into a query string the API's [FromQuery] binding understands:
    /// nested objects become <c>Parent.Child=value</c> (e.g. <c>Filters.IsOverdue=true</c>),
    /// values use the invariant culture (dates as yyyy-MM-dd, decimals with a dot), nulls are skipped.
    /// </summary>
    public static string BuildQueryString(string baseUrl, object? queryObject)
    {
        if (queryObject is null) return baseUrl;

        List<string> pairs = new();
        AppendQueryPairs(pairs, prefix: null, queryObject);

        return pairs.Count == 0 ? baseUrl : $"{baseUrl}?{string.Join("&", pairs)}";
    }

    private static void AppendQueryPairs(List<string> pairs, string? prefix, object value)
    {
        foreach (PropertyInfo property in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0) continue;

            object? propertyValue = property.GetValue(value);
            if (propertyValue is null) continue;

            string key = prefix is null ? property.Name : $"{prefix}.{property.Name}";

            if (TryFormatScalar(propertyValue, out string? formatted))
            {
                pairs.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(formatted!)}");
            }
            else if (propertyValue is IEnumerable sequence)
            {
                foreach (object? item in sequence)
                {
                    if (item != null && TryFormatScalar(item, out string? itemFormatted))
                        pairs.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(itemFormatted!)}");
                }
            }
            else
            {
                AppendQueryPairs(pairs, key, propertyValue);
            }
        }
    }

    private static bool TryFormatScalar(object value, out string? formatted)
    {
        formatted = value switch
        {
            string s => s,
            DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTime dt => dt.ToString("O", CultureInfo.InvariantCulture),
            bool b => b ? "true" : "false",
            Enum e => e.ToString(),
            Guid g => g.ToString(),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => null
        };

        return formatted != null;
    }
}

/// <summary>
/// Response wrapper for API calls, providing success status, data, HTTP status code, and error message.
/// </summary>
public class ApiResponse<T>
{
    public bool IsSuccess { get; private init; }
    public T? Data { get; private init; }
    public HttpStatusCode StatusCode { get; private init; }
    public string? ErrorMessage { get; private init; }

    public static ApiResponse<T> Ok(T data) => new()
    {
        IsSuccess = true,
        Data = data,
        StatusCode = HttpStatusCode.OK
    };

    public static ApiResponse<T> Fail(HttpStatusCode code, string message) => new()
    {
        IsSuccess = false,
        StatusCode = code,
        ErrorMessage = message
    };
}
