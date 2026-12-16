using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Yuai.Target.WinUI;

/// <summary>
/// `yuai-wire/v1` Server -&gt; Client VM handoff envelope.
/// </summary>
public sealed record HandoffEnvelope(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("bundle_url")] string BundleUrl,
    [property: JsonPropertyName("bundle_hash")] string? BundleHash,
    [property: JsonPropertyName("snapshot")] string Snapshot,
    [property: JsonPropertyName("bridge_url")] string BridgeUrl,
    [property: JsonPropertyName("mode")] string Mode = "hydrate"
);

/// <summary>
/// Client-side `yuai-wire/v1` VM handoff &amp; Source Bridge client for WinUI 3 (`HttpClient` + `System.Text.Json`).
/// </summary>
public static class YuaiBridgeClient
{
    private static readonly HttpClient DefaultHttpClient = new();

    /// <summary>
    /// Decode a base64-encoded `.ysnap` payload from a <see cref="HandoffEnvelope"/>,
    /// stripping the leading 32-byte HMAC-SHA256 tag when <paramref name="stripMac"/> is true
    /// and the payload exceeds 32 bytes.
    /// </summary>
    public static byte[] DecodeSnapshot(string base64, bool stripMac = true)
    {
        var raw = Convert.FromBase64String(base64);
        return stripMac && raw.Length > 32 ? raw[32..] : raw;
    }

    /// <summary>
    /// Fetch a `yuai-wire/v1` <see cref="HandoffEnvelope"/> from `GET /_yuai/handoff?...`.
    /// </summary>
    public static async Task<HandoffEnvelope> FetchHandoffAsync(
        string url,
        HttpClient? httpClient = null,
        IReadOnlyDictionary<string, string>? headers = null,
        CancellationToken cancellationToken = default)
    {
        var client = httpClient ?? DefaultHttpClient;
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (headers is not null)
        {
            foreach (var (k, v) in headers)
            {
                req.Headers.TryAddWithoutValidation(k, v);
            }
        }

        using var res = await client.SendAsync(req, cancellationToken).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<HandoffEnvelope>(body)
            ?? throw new JsonException("Failed to deserialize Yuai HandoffEnvelope.");
    }

    /// <summary>
    /// Resolve remote `demands` and `commands` in an `OutputBatch` JSON string by posting
    /// `yuai-wire/v1` batches to <paramref name="bridgeUrl"/> and feeding `BridgeResponse` items
    /// back into the local VM via <paramref name="dispatch"/>.
    /// </summary>
    /// <returns>All `OutputBatch` JSON strings produced (starting with <paramref name="batchJson"/>).</returns>
    public static async Task<IReadOnlyList<string>> ResolveBridgeBatchAsync(
        string bridgeUrl,
        string batchJson,
        Func<string, string> dispatch,
        HttpClient? httpClient = null,
        IReadOnlyDictionary<string, string>? headers = null,
        int maxRounds = 8,
        CancellationToken cancellationToken = default)
    {
        var client = httpClient ?? DefaultHttpClient;
        var allBatches = new List<string> { batchJson };
        var pending = ExtractBridgeRequests(batchJson);

        for (var round = 0; round < maxRounds; round++)
        {
            if (pending.Count == 0) break;

            var payload = new JsonObject { ["requests"] = pending }.ToJsonString();
            using var req = new HttpRequestMessage(HttpMethod.Post, bridgeUrl)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (headers is not null)
            {
                foreach (var (k, v) in headers)
                {
                    req.Headers.TryAddWithoutValidation(k, v);
                }
            }

            using var res = await client.SendAsync(req, cancellationToken).ConfigureAwait(false);
            res.EnsureSuccessStatusCode();
            var replyBody = await res.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var replyNode = JsonNode.Parse(replyBody)?.AsObject();
            var responses = replyNode?["responses"] as JsonArray;
            if (responses is null || responses.Count == 0) break;

            var nextRequests = new JsonArray();
            foreach (var item in responses)
            {
                if (item is not JsonObject msg) continue;
                var type = msg["type"]?.GetValue<string>();
                if (type is "data_result" or "stream_delta" or "command_result")
                {
                    var outBatchJson = dispatch(msg.ToJsonString());
                    allBatches.Add(outBatchJson);
                    foreach (var next in ExtractBridgeRequests(outBatchJson))
                    {
                        if (next is not null)
                        {
                            nextRequests.Add(next.DeepClone());
                        }
                    }
                }
            }
            pending = nextRequests;
        }

        return allBatches;
    }

    private static JsonArray ExtractBridgeRequests(string batchJson)
    {
        var batch = JsonNode.Parse(batchJson)?.AsObject();
        var requests = new JsonArray();
        if (batch is null) return requests;

        if (batch["commands"] is JsonArray commands)
        {
            foreach (var item in commands)
            {
                if (item is not JsonObject cmd) continue;
                requests.Add(new JsonObject
                {
                    ["op"] = "command",
                    ["command_id"] = cmd["command_id"]?.DeepClone() ?? JsonValue.Create(0),
                    ["source"] = cmd["source"]?.DeepClone() ?? JsonValue.Create(""),
                    ["command"] = cmd["command"]?.DeepClone() ?? JsonValue.Create(""),
                    ["args"] = cmd["args"]?.DeepClone() ?? new JsonObject(),
                });
            }
        }

        if (batch["demands"] is JsonArray demands)
        {
            foreach (var item in demands)
            {
                if (item is not JsonObject d) continue;
                var op = d["op"]?.GetValue<string>();
                if (op is "subscribe" or "refresh")
                {
                    requests.Add(new JsonObject
                    {
                        ["op"] = op,
                        ["demand_id"] = d["demand_id"]?.DeepClone() ?? JsonValue.Create(""),
                        ["source"] = d["source"]?.DeepClone() ?? JsonValue.Create(""),
                        ["query"] = d["query"]?.DeepClone() ?? JsonValue.Create(""),
                        ["args"] = d["args"]?.DeepClone() ?? new JsonObject(),
                    });
                }
                else if (op == "unsubscribe")
                {
                    requests.Add(new JsonObject
                    {
                        ["op"] = "unsubscribe",
                        ["demand_id"] = d["demand_id"]?.DeepClone() ?? JsonValue.Create(""),
                    });
                }
            }
        }

        return requests;
    }
}
