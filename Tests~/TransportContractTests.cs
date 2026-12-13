using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    public static IEnumerable<object[]> CreditCases()
    {
        using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"test-vectors/http-contract.json")));
        foreach(var vector in doc.RootElement.GetProperty("credits").GetProperty("cases").EnumerateArray())yield return new object[]{vector.GetRawText()};
    }
    [Theory, MemberData(nameof(CreditCases))]
    public async Task SharedCreditWireContract(string json)
    {
        using var doc=JsonDocument.Parse(json);var vector=doc.RootElement;
        using var adapted=JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new {statuses=new[]{vector.GetProperty("status").GetInt32()},body=vector.GetProperty("body").GetString(),truncatedBody=vector.TryGetProperty("truncatedBody",out var truncated) && truncated.GetBoolean()}));
        var transport=new Fixture(adapted.RootElement);var client=new PermitCoreClient("https://sdk.example.invalid",transport,enableOfflineCache:false);
        var consume=vector.GetProperty("operation").GetString()=="creditConsume";
        var operation=vector.GetProperty("operation").GetString();var post=operation!="creditBalance";CreditResult result;
        if(operation=="creditGrant")result=await client.GrantCreditsAsync("QA-CREDIT-KEY",5,"qa-credit-request-0001","permit_credits_test_QA_SERVER_ONLY","qa_render");
        else if(operation=="creditReverse")result=await client.ReverseCreditGrantAsync("QA-CREDIT-KEY","qa-credit-request-0001","permit_credits_test_QA_SERVER_ONLY");
        else if(operation=="creditReference"){var reference=await client.CreateTopUpReferenceAsync("QA-CREDIT-KEY","permit_credits_test_QA_SERVER_ONLY");if(vector.TryGetProperty("expectedReference",out var expectedRef)){Assert.Equal(expectedRef.GetString(),reference.Reference);Assert.Equal(vector.GetProperty("expectedExpiresAt").GetString(),reference.ExpiresAt);}result=new CreditResult{Allowed=reference.Reference!=null,ErrorCode=reference.ErrorCode};}
        else result=consume ? await client.ConsumeCreditsAsync("QA-CREDIT-KEY",5,"qa-credit-request-0001","permit_credits_test_QA_SERVER_ONLY","qa_render") : await client.GetCreditBalanceAsync("QA-CREDIT-KEY");
        Assert.Equal(vector.GetProperty("expectedAllowed").GetBoolean(),result.Allowed);Assert.Equal(vector.GetProperty("expectedErrorCode").GetString(),result.ErrorCode);
        Assert.Equal(1,transport.Posts);Assert.Equal(vector.TryGetProperty("path",out var expectedPath)?expectedPath.GetString():consume?"/api/v1/credits/consume":"/api/v1/credits/balance?licenseKey=QA-CREDIT-KEY",new Uri(transport.RequestUrl).PathAndQuery);
        Assert.Equal(post,transport.RequestHeaders.ContainsKey("X-Api-Key"));
        if(vector.TryGetProperty("request",out var request)){using var actual=JsonDocument.Parse(transport.RequestBody);Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(request.GetRawText()),System.Text.Json.Nodes.JsonNode.Parse(actual.RootElement.GetRawText())));}
        else if(consume){Assert.Equal("permit_credits_test_QA_SERVER_ONLY",transport.RequestHeaders["X-Api-Key"]);using var body=JsonDocument.Parse(transport.RequestBody);Assert.Equal(4,body.RootElement.EnumerateObject().Count());Assert.Equal(5,body.RootElement.GetProperty("amount").GetInt64());Assert.Equal("QA-CREDIT-KEY",body.RootElement.GetProperty("licenseKey").GetString());Assert.Equal("qa-credit-request-0001",body.RootElement.GetProperty("idempotencyKey").GetString());Assert.Equal("qa_render",body.RootElement.GetProperty("reason").GetString());}
        else Assert.Equal("",transport.RequestBody);
        if(vector.TryGetProperty("expectedAmounts",out var amounts)){
            Assert.Equal(long.Parse(amounts.GetProperty("remaining").GetString()),result.Remaining);
            Assert.Equal(long.Parse(amounts.GetProperty("allowanceRemaining").GetString()),result.AllowanceRemaining);
            Assert.Equal(long.Parse(amounts.GetProperty("topUpRemaining").GetString()),result.TopUpRemaining);
            Assert.Equal(vector.GetProperty("expected").GetProperty("replayed").GetBoolean(),result.Replayed);
            Assert.Equal(vector.GetProperty("expected").GetProperty("periodEndsAt").GetString(),result.PeriodEndsAt);
        }
    }

    [Fact]
    public async Task Credits_LegacyTransportRemainsCompatibleButCannotConsumeWithoutHeaders()
    {
        var transport=new LegacyCreditTransport();
        var client=new PermitCoreClient("https://sdk.example.invalid",transport,enableOfflineCache:false);
        var result=await client.ConsumeCreditsAsync("QA-CREDIT-KEY",1,"owned-unity-job-01","permit_credits_test_QA_SERVER_ONLY");
        Assert.False(result.Allowed);Assert.Equal("transport_headers_unsupported",result.ErrorCode);Assert.Equal(0,transport.Posts);
        Assert.True((await client.GetCreditBalanceAsync("QA-CREDIT-KEY")).Allowed);
        Assert.Equal("transport_headers_unsupported",(await client.GrantCreditsAsync("QA-CREDIT-KEY",1,"owned-job-01","permit_credits_test_QA_SERVER_ONLY")).ErrorCode);
        Assert.Equal("transport_headers_unsupported",(await client.ReverseCreditGrantAsync("QA-CREDIT-KEY","owned-job-01","permit_credits_test_QA_SERVER_ONLY")).ErrorCode);
        Assert.Equal("transport_headers_unsupported",(await client.CreateTopUpReferenceAsync("QA-CREDIT-KEY","permit_credits_test_QA_SERVER_ONLY")).ErrorCode);
        Assert.Equal(0,transport.Posts);
    }
    private sealed class LegacyCreditTransport : IPermitCoreTransport
    {
        public int Posts;
        public Task<TransportResponse> GetAsync(string url,int timeoutSeconds) => Task.FromResult(new TransportResponse(true,200,"{\"allowed\":true,\"remaining\":0,\"allowanceRemaining\":0,\"topUpRemaining\":0,\"periodEndsAt\":null,\"replayed\":false,\"errorCode\":null}"));
        public Task<TransportResponse> PostAsync(string url,string jsonBody,int timeoutSeconds) {Posts++;return Task.FromResult(new TransportResponse(false,0,""));}
    }

    private sealed class Fixture : IPermitCoreHeaderTransport
    {
        private readonly JsonElement vector;
        public int Posts, Nonces, Redirects, Timeout;
        public string RequestUrl, RequestBody;
        public IReadOnlyDictionary<string,string> RequestHeaders = new Dictionary<string,string>();
        public Fixture(JsonElement vector) { this.vector = vector.Clone(); }
        public Task<TransportResponse> GetAsync(string url, int timeoutSeconds) { RequestUrl=url;RequestBody="";RequestHeaders=new Dictionary<string,string>();return Respond(url, timeoutSeconds); }
        public Task<TransportResponse> PostAsync(string url, string jsonBody, int timeoutSeconds) {RequestUrl=url;RequestBody=jsonBody;RequestHeaders=new Dictionary<string,string>();return Respond(url,timeoutSeconds);}
        public Task<TransportResponse> PostWithHeadersAsync(string url,string jsonBody,int timeoutSeconds,IReadOnlyDictionary<string,string> headers)
        {RequestUrl=url;RequestBody=jsonBody;RequestHeaders=headers;return Respond(url,timeoutSeconds);}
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
            return Task.FromResult(new TransportResponse(!vector.TryGetProperty("truncatedBody",out var truncated) || !truncated.GetBoolean(),status,body));
        }
    }
}
