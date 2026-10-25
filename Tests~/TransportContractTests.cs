using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;
using System.Text.Json;
using PermitCore;

namespace PermitCore.Tests;

public class TransportContractTests
{
    public static IEnumerable<object[]> Cases()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "test-vectors/http-contract.json")));
        foreach (var v in doc.RootElement.GetProperty("transportCases").EnumerateArray()) yield return new object[] {v.GetRawText()};
    }

    [Theory, MemberData(nameof(Cases))]
    public async Task SharedTransportContract(string json)
    {
        using var doc = JsonDocument.Parse(json); var v = doc.RootElement;
        var server = new Fixture(v);
        var client = new PermitCoreClient("https://sdk.example.invalid", server, enableOfflineCache: false, maxRetries: v.TryGetProperty("maxRetries", out var retries) ? retries.GetInt32() : 2);
        var op = v.GetProperty("operation").GetString();
        LicenseResult license = null; FloatingSession floating = null; bool success = false;
        switch (op)
        {
            case "validate": license = await client.ValidateAsync("QA-TRANSPORT-KEY"); break;
            case "activate": license = await client.ActivateAsync("QA-TRANSPORT-KEY", "qa-device"); break;
            case "checkout": floating = await client.CheckoutAsync("QA-TRANSPORT-KEY", "qa-device"); break;
            case "heartbeat": floating = await client.HeartbeatAsync("qa-token"); break;
            case "meter": success = await client.MeterAsync("QA-TRANSPORT-KEY", "qa_export"); break;
            case "deactivate": success = await client.DeactivateAsync("qa-tenant", "QA-TRANSPORT-KEY", "11111111-2222-3333-4444-555555555555"); break;
            case "checkin": success = await client.TryCheckinAsync("qa-token"); break;
            default: Assert.Fail("Unknown shared operation"); break;
        }
        if (license != null)
        {
            success = license.IsValid;
            Assert.Equal(v.GetProperty("expectedOffline").GetBoolean(), license.IsOffline);
            Assert.Equal(v.GetProperty("expectedErrorCode").GetString(), license.ErrorCode ?? "");
        }
        if (floating != null) success = floating.Success;
        Assert.Equal(v.GetProperty("expectedSuccess").GetBoolean(), success);
        Assert.Equal(v.GetProperty("expectedRequests").GetInt32(), server.Posts);
        Assert.Equal(v.TryGetProperty("expectedNonceRequests", out var nonce) ? nonce.GetInt32() : 0, server.Nonces);
        Assert.Equal(0, server.Redirects);
    }

    [Fact]
    public async Task ConfigurationAndTimeoutForwarding()
    {
        using var doc = JsonDocument.Parse("{\"statuses\":[200],\"body\":\"{\\\"isValid\\\":true}\"}");
        var transport = new Fixture(doc.RootElement);
        foreach (var retries in new[] {-1, 6})
            Assert.Throws<ArgumentOutOfRangeException>(() => new PermitCoreClient("https://sdk.example.invalid", transport, maxRetries: retries));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PermitCoreClient("https://sdk.example.invalid", transport, timeoutSeconds: 0));
        var client = new PermitCoreClient("https://sdk.example.invalid", transport, enableOfflineCache:false, timeoutSeconds: 3, maxRetries:0);
        Assert.True((await client.ValidateAsync("QA-TRANSPORT-KEY")).IsValid);
        Assert.Equal(3, transport.Timeout);
        Assert.Equal(1, transport.Posts);
    }

    private sealed class Fixture : IPermitCoreTransport
    {
        private readonly JsonElement vector;
        public int Posts, Nonces, Redirects, Timeout;
        public Fixture(JsonElement vector) { this.vector = vector.Clone(); }
        public Task<TransportResponse> GetAsync(string url, int timeoutSeconds) => Respond(url, timeoutSeconds);
        public Task<TransportResponse> PostAsync(string url, string jsonBody, int timeoutSeconds) => Respond(url, timeoutSeconds);
        private Task<TransportResponse> Respond(string url, int timeoutSeconds)
        {
            Timeout = timeoutSeconds;
            var path = new Uri(url).AbsolutePath;
            if (path == "/redirect-target") Redirects++;
            bool nonce = path == "/api/v1/nonce";
            int index = nonce ? Nonces++ : Posts++;
            var statuses = nonce ? vector.TryGetProperty("nonceStatuses", out var ns) ? ns : default : vector.GetProperty("statuses");
            int status = statuses.ValueKind == JsonValueKind.Undefined ? 200 : statuses[Math.Min(index,statuses.GetArrayLength()-1)].GetInt32();
            string body = nonce ? vector.TryGetProperty("nonceBody",out var nb) ? nb.GetString() : "{\"nonce\":\"qa-nonce\"}" : vector.GetProperty("body").GetString();
            return Task.FromResult(new TransportResponse(true,status,body));
        }
    }
}
