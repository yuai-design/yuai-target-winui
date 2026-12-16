using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yuai.Target.WinUI;

static void Expect(bool condition, string message)
{
    if (!condition)
    {
        Console.Error.WriteLine($"FAIL: {message}");
        Environment.Exit(1);
    }
}

// 1. Validate winui.port.json
var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
var manifestPath = Path.Combine(repoRoot, "winui.port.json");
Expect(File.Exists(manifestPath), $"winui.port.json should exist at {manifestPath}");
var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))?.AsObject();
Expect(manifest is not null, "winui.port.json should parse as JSON object");
Expect(manifest!["version"]?.GetValue<int>() > 0, "winui.port.json should have positive version");
var ports = manifest["ports"] as JsonArray;
Expect(ports is not null && ports.Count > 0, "winui.port.json should define at least one port");

// 2. Test DecodeSnapshot MAC stripping
var macPlusBody = new byte[36];
Array.Fill(macPlusBody, (byte)0xAA, 0, 32);
macPlusBody[32] = 0xDE;
macPlusBody[33] = 0xAD;
macPlusBody[34] = 0xBE;
macPlusBody[35] = 0xEF;
var b64 = Convert.ToBase64String(macPlusBody);

var stripped = YuaiBridgeClient.DecodeSnapshot(b64, stripMac: true);
Expect(stripped.SequenceEqual(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }), "DecodeSnapshot strips 32-byte MAC");

var full = YuaiBridgeClient.DecodeSnapshot(b64, stripMac: false);
Expect(full.Length == 36, "DecodeSnapshot(stripMac: false) preserves all 36 bytes");

// 3. Test FetchHandoffAsync and ResolveBridgeBatchAsync with a mock HttpMessageHandler
var bridgeBodies = new List<string>();
using var httpClient = new HttpClient(new MockHttpHandler(async req =>
{
    var path = req.RequestUri!.AbsolutePath;
    if (path == "/_yuai/handoff")
    {
        var json = """
        {
          "version": 1,
          "bundle_url": "https://example.test/app.ybc",
          "bundle_hash": "sha256:winui",
          "snapshot": "AQID",
          "bridge_url": "https://example.test/_yuai/bridge",
          "mode": "hydrate"
        }
        """;
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }

    if (path == "/_yuai/bridge")
    {
        bridgeBodies.Add(await req.Content!.ReadAsStringAsync());
        var reply = """
        {
          "responses": [
            { "type": "data_result", "demand_id": "d1", "data": { "status": "ok" } }
          ]
        }
        """;
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(reply, Encoding.UTF8, "application/json")
        };
    }

    return new HttpResponseMessage(HttpStatusCode.NotFound);
}));

var envelope = await YuaiBridgeClient.FetchHandoffAsync(
    "https://example.test/_yuai/handoff",
    httpClient: httpClient);
Expect(envelope.Version == 1, "envelope.Version == 1");
Expect(envelope.BundleUrl == "https://example.test/app.ybc", "envelope.BundleUrl matches");
Expect(envelope.BundleHash == "sha256:winui", "envelope.BundleHash matches");
Expect(envelope.Mode == "hydrate", "envelope.Mode == hydrate");

var initialBatch = """
{
  "patches": [],
  "demands": [
    { "op": "subscribe", "demand_id": "d1", "source": "api", "query": "status", "args": {} }
  ],
  "commands": [
    { "command_id": 1, "source": "api", "command": "ping", "args": {} }
  ]
}
""";

var dispatched = new List<string>();
var batches = await YuaiBridgeClient.ResolveBridgeBatchAsync(
    envelope.BridgeUrl,
    initialBatch,
    msgJson =>
    {
        dispatched.Add(msgJson);
        return """{"patches":[{"op":"set_text","node_id":1,"text":"ok"}]}""";
    },
    httpClient: httpClient);

Expect(bridgeBodies.Count == 1, "posted 1 bridge request batch");
var sentRequests = JsonNode.Parse(bridgeBodies[0])?["requests"] as JsonArray;
Expect(sentRequests is not null && sentRequests.Count == 2, "sent command + subscribe requests");
Expect(dispatched.Count == 1, "dispatched 1 data_result back to VM");
Expect(batches.Count == 2, "returned initial + resolved batch");

Console.WriteLine("OK: yuai-target-winui BridgeClientTests passed");

sealed class MockHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => handler(request);
}
