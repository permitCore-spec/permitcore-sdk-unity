using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using PermitCore;
using Xunit;

namespace PermitCore.Tests
{
    public class HttpAuthorityTests
    {
        public static IEnumerable<object[]> Cases()
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "test-vectors", "http-contract.json")));
            foreach (var vector in document.RootElement.GetProperty("httpAuthority").EnumerateArray().Concat(document.RootElement.GetProperty("httpLicenseResponses").EnumerateArray()).Concat(document.RootElement.GetProperty("httpTransientResponses").EnumerateArray()))
                foreach (var operation in new[] { "validate", "activate" })
                    yield return new object[] { operation, vector.GetProperty("status").GetInt32(), vector.GetProperty("body").GetString(), vector.GetProperty("errorCode").GetString(), vector.TryGetProperty("expectedValid", out var valid) && valid.GetBoolean(), vector.TryGetProperty("expectedOffline", out var offline) && offline.GetBoolean(), vector.TryGetProperty("truncatedBody", out var truncated) && truncated.GetBoolean() };
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public async Task HttpResultMatchesSharedContract(string operation, int status, string body, string errorCode, bool expectedValid, bool expectedOffline, bool truncatedBody)
        {
            var transport = new RejectionTransport(status, body, truncatedBody);
            var client = new PermitCoreClient("https://example.invalid", transport, enableOfflineCache: false);
            var result = operation == "validate"
                ? await client.ValidateAsync("QA-HTTP-REJECTED")
                : await client.ActivateAsync("QA-HTTP-REJECTED", "qa-device");
            Assert.Equal(operation == "validate" && status >= 500 ? 3 : 1, transport.Posts);
            Assert.Equal(expectedValid, result.IsValid);
            Assert.Equal(expectedOffline, result.IsOffline);
            Assert.Equal(errorCode, result.ErrorCode ?? "");
        }

        private sealed class RejectionTransport : IPermitCoreTransport
        {
            private readonly int _status;
            private readonly string _body;
            private readonly bool _truncated;
            public int Posts { get; private set; }
            public RejectionTransport(int status, string body, bool truncated) { _status = status; _body = body; _truncated = truncated; }
            public Task<TransportResponse> GetAsync(string url, int timeoutSeconds)
            {
                Assert.EndsWith("/api/v1/nonce", url);
                return Task.FromResult(new TransportResponse(true, 200, "{\"nonce\":\"qa-nonce\"}"));
            }
            public Task<TransportResponse> PostAsync(string url, string jsonBody, int timeoutSeconds)
            {
                Assert.Contains("QA-HTTP-REJECTED", jsonBody);
                Posts++;
                // Same status/transport-success semantics as UnityWebRequestTransport.
                return Task.FromResult(new TransportResponse(!_truncated, _status, _truncated ? "" : _body));
            }
        }
    }
}
