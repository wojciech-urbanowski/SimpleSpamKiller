using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SimpleSpamKiller.Core;
using SimpleSpamKiller.Core.Cloud;

namespace SimpleSpamKiller.Cloud;

/// <summary>
/// Funkcje agenta przez Data API Supabase: <c>POST /rest/v1/rpc/&lt;funkcja&gt;</c>, klucz publikowalny w nagłówku
/// <c>apikey</c> (rola <c>anon</c>), token agenta w treści. Błędy funkcji (SQLSTATE w polu <c>code</c>) zamienia na
/// <see cref="CloudErrorKind"/>; token i treść żądań nie trafiają do komunikatów wyjątków.
/// </summary>
public sealed class SupabaseAgentApi : ICloudAgentApi
{
    private readonly HttpClient _http;
    private readonly Uri _rpcBase;
    private readonly string _publishableKey;
    private readonly string _token;

    public SupabaseAgentApi(HttpClient http, Uri projectUrl, string publishableKey, string agentToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(agentToken);
        _http = http;
        _rpcBase = RpcBase(projectUrl);
        _publishableKey = publishableKey;
        _token = agentToken;
    }

    public override string ToString() => $"SupabaseAgentApi {{ {_rpcBase.Host} }}";

    /// <summary>Jednorazowy kod rejestracji i klucz publiczny agenta → token agenta.</summary>
    public static async Task<EnrollResult> EnrollAsync(HttpClient http, Uri projectUrl, string publishableKey, string code, string publicKey,
        CancellationToken cancellationToken)
    {
        var json = await CallAsync(http, RpcBase(projectUrl), publishableKey, "agent_enroll",
            new JsonObject { ["p_code"] = code.Trim(), ["p_public_key"] = publicKey }, cancellationToken).ConfigureAwait(false);
        return Deserialize<EnrollResult>("agent_enroll", json);
    }

    public async Task<PollResult> PollAsync(long knownVersion, string catalogHash, string agentVersion, JsonObject status,
        CancellationToken cancellationToken)
    {
        var json = await CallAsync(_http, _rpcBase, _publishableKey, "agent_poll", new JsonObject
        {
            ["p_token"] = _token,
            ["p_known_version"] = knownVersion,
            ["p_catalog_hash"] = catalogHash,
            ["p_agent_version"] = agentVersion,
            ["p_status"] = status.DeepClone(),
        }, cancellationToken).ConfigureAwait(false);
        return Deserialize<PollResult>("agent_poll", json);
    }

    public async Task CatalogPutAsync(string hash, JsonArray definitions, string agentVersion, CancellationToken cancellationToken) =>
        await CallAsync(_http, _rpcBase, _publishableKey, "agent_catalog_put", new JsonObject
        {
            ["p_token"] = _token,
            ["p_hash"] = hash,
            ["p_definitions"] = definitions.DeepClone(),
            ["p_agent_version"] = agentVersion,
        }, cancellationToken).ConfigureAwait(false);

    private static T Deserialize<T>(string function, string json)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, CloudConfigDocument.JsonOptions)
                ?? throw new CloudApiException(CloudErrorKind.Invalid, $"{function}: pusta odpowiedź chmury");
        }
        catch (JsonException e)
        {
            throw new CloudApiException(CloudErrorKind.Invalid, $"{function}: odpowiedź chmury niezgodna z protokołem ({e.Message})", inner: e);
        }
    }

    private static async Task<string> CallAsync(HttpClient http, Uri rpcBase, string publishableKey, string function, JsonObject args,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(rpcBase, function))
        {
            Content = new StringContent(args.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("apikey", publishableKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("SimpleSpamKiller", AppInfo.Version));

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new CloudApiException(CloudErrorKind.Unavailable, $"{function}: brak połączenia z chmurą ({e.Message})", inner: e);
        }
        catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new CloudApiException(CloudErrorKind.Unavailable, $"{function}: chmura nie odpowiedziała w czasie", inner: e);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw Failure(function, response.StatusCode, body);
            return body;
        }
    }

    /// <summary>Błąd Data API: <c>{"code": "&lt;SQLSTATE albo PGRST…&gt;", "message": …}</c>.</summary>
    internal static CloudApiException Failure(string function, HttpStatusCode status, string body)
    {
        string? code = null;
        string? message = null;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (document.RootElement.TryGetProperty("code", out var c))
                    code = c.ValueKind == JsonValueKind.String ? c.GetString() : c.ToString();
                if (document.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
                    message = m.GetString();
            }
        }
        catch (JsonException)
        {
            // Treść bez JSON (np. strona błędu bramki) – zostaje sam kod HTTP.
        }

        var kind = code switch
        {
            "28000" => CloudErrorKind.Unauthorized,
            "PGRST202" => CloudErrorKind.Invalid, // brak funkcji – baza bez migracji albo starsza niż agent
            _ when status is HttpStatusCode.Unauthorized => CloudErrorKind.Unauthorized, // zły klucz publikowalny
            _ when (int)status >= 500 || status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests => CloudErrorKind.Unavailable,
            _ => CloudErrorKind.Invalid,
        };
        var text = message ?? (body.Length > 200 ? body[..200] : body);
        return new CloudApiException(kind, $"{function}: {(int)status} {text}", code);
    }

    private static Uri RpcBase(Uri projectUrl) => new(new Uri(projectUrl.GetLeftPart(UriPartial.Authority)), "/rest/v1/rpc/");
}
