using System;
using System.IO;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace PermitCore.Tests;

public sealed class CacheTrustTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pc-cache-trust-" + Guid.NewGuid());
    private readonly ECDsa _trusted = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private const string Key = "PERMIT-CACHE-TEST";
    private static readonly Guid Product = Guid.Parse("3c127b6d-0723-4215-9a39-a13cfd838011");
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private string Pin => Convert.ToBase64String(_trusted.ExportSubjectPublicKeyInfo());
    private string GracePath => Path.Combine(_directory, ".permitcore_cache_v2_" + Hash(Key));
    private string OfflinePath => Path.Combine(_directory, ".permitcore_offline_v2_" + Hash("device"));

    public CacheTrustTests() => Directory.CreateDirectory(_directory);

    private sealed class Disconnected : IPermitCoreTransport
    {
        public Task<TransportResponse> GetAsync(string url, int timeoutSeconds) => Task.FromResult(new TransportResponse(false, 0, ""));
        public Task<TransportResponse> PostAsync(string url, string body, int timeoutSeconds) => Task.FromResult(new TransportResponse(false, 0, ""));
    }
    private PermitCoreClient Client(params string[] pins) => new("http://unused.invalid", new Disconnected(),
        cacheDirectory: _directory, trustedPublicKeys: pins, deviceId: " DEVICE ");

    private string Sign(string prefix, object payload, bool attacker = false)
    {
        static string B64(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var body = B64(JsonSerializer.SerializeToUtf8Bytes(payload));
        return prefix + "." + body + "." + B64((attacker ? _attacker : _trusted).SignData(Encoding.UTF8.GetBytes(body), HashAlgorithmName.SHA256));
    }

    private Dictionary<string, object> Proof() => new()
    {
        ["version"] = 1, ["licenseKeySha256"] = Hash(Key), ["productId"] = Product,
        ["deviceId"] = "device", ["deviceActivated"] = true, ["nodeLocked"] = true,
        ["isValid"] = true, ["validUntil"] = DateTime.UtcNow.AddHours(1)
    };

    [Fact]
    public async Task ConfiguredPinAndMatchingContextAuthorizeOffline()
    {
        File.WriteAllText(GracePath, JsonSerializer.Serialize(new { token = Sign("pc_grace_v1", Proof()) }));
        var client = Client(Pin);
        Assert.True((await client.ValidateAsync(Key, expectedProductId: Product.ToString())).IsValid);
        Assert.True((await client.ActivateAsync(Key, expectedProductId: Product.ToString())).IsValid);
    }

    [Theory]
    [InlineData("licenseKeySha256", "wrong")]
    [InlineData("licenseKeySha256", null)]
    [InlineData("productId", null)]
    [InlineData("productId", "a35941ea-baa2-4934-96d4-28992fdb5bf2")]
    [InlineData("deviceId", "other")]
    [InlineData("deviceId", null)]
    [InlineData("validUntil", "bad")]
    public async Task SignedButIncorrectContextCannotAuthorize(string field, string value)
    {
        var proof = Proof(); proof[field] = value;
        File.WriteAllText(GracePath, JsonSerializer.Serialize(new { token = Sign("pc_grace_v1", proof) }));
        var client = Client(Pin);
        Assert.False((await client.ValidateAsync(Key, expectedProductId: Product.ToString())).IsValid);
        Assert.False((await client.ActivateAsync(Key, expectedProductId: Product.ToString())).IsValid);
    }

    [Fact]
    public async Task CacheKeyCannotEstablishTrustAndMissingPinsFailClosed()
    {
        File.WriteAllText(GracePath, JsonSerializer.Serialize(new
        {
            token = Sign("pc_grace_v1", Proof(), attacker: true),
            publicKey = Convert.ToBase64String(_attacker.ExportSubjectPublicKeyInfo())
        }));
        var client = Client(Pin);
        Assert.False((await client.ValidateAsync(Key)).IsValid);
        File.WriteAllText(GracePath, JsonSerializer.Serialize(new { token = Sign("pc_grace_v1", Proof()), publicKey = Pin }));
        var unpinned = Client();
        Assert.False((await unpinned.ValidateAsync(Key)).IsValid);
        var rotation = Client(Convert.ToBase64String(_attacker.ExportSubjectPublicKeyInfo()), Pin);
        Assert.True((await rotation.ValidateAsync(Key)).IsValid);
    }

    [Fact]
    public void ManualOfflineCacheReverifiesOriginalToken()
    {
        var client = Client(Pin);
        var token = Sign("pc_offline_v1", new { version = 1, deviceId = "device", productId = Product, expiresAt = DateTime.UtcNow.AddHours(1) });
        Assert.True(client.ActivateOffline(token, expectedProductId: Product.ToString()).IsValid);
        using var entry = JsonDocument.Parse(File.ReadAllText(OfflinePath));
        Assert.Equal(token, entry.RootElement.GetProperty("token").GetString());
        Assert.Single(entry.RootElement.EnumerateObject());
        Assert.True(client.ValidateOffline(expectedProductId: Product.ToString()).IsValid);
        Assert.False(client.ValidateOffline(expectedProductId: Guid.NewGuid().ToString()).IsValid);
        File.WriteAllText(OfflinePath, JsonSerializer.Serialize(new { deviceId = "device", isValid = true, expiresAt = DateTime.UtcNow.AddYears(1) }));
        Assert.False(client.ValidateOffline().IsValid);
        File.WriteAllText(OfflinePath, JsonSerializer.Serialize(new { token = Sign("pc_offline_v1", new { version = 1, deviceId = "device", expiresAt = DateTime.UtcNow.AddHours(1) }, attacker: true) }));
        Assert.False(client.ValidateOffline().IsValid);
    }

    public void Dispose()
    {
        _trusted.Dispose(); _attacker.Dispose(); Directory.Delete(_directory, recursive: true);
    }
}
