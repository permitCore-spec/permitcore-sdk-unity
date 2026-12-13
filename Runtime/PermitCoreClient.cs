// Official PermitCore client for Unity (https://permitcore.dev). Only UnityWebRequestTransport.cs
// and HardwareId's Unity-specific sibling touch UnityEngine — everything here is plain,
// portable C#, directly testable outside the Unity Editor.
//
// Quick start:
//   var client = new PermitCoreClient("https://api.permitcore.dev");
//   var result = await client.ValidateAsync("PERMIT-XXXX-XXXX-XXXX-XXXX");
//   if (result.IsValid) Debug.Log("Valid! Product: " + result.ProductName);
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace PermitCore
{
    public sealed class PermitCoreClient
    {
        private readonly string _baseUrl;
        private readonly IPermitCoreTransport _transport;
        private readonly bool _enableCache;
        private readonly string _cacheDirectory;
        private readonly int _timeoutSeconds;
        private readonly string[] _trustedPublicKeys;
        private readonly string _deviceId;
        private readonly int _maxRetries;

        /// <param name="baseUrl">Your PermitCore API base URL, e.g. "https://api.permitcore.dev".</param>
        /// <param name="transport">HTTP transport. Defaults to <see cref="UnityWebRequestTransport"/>
        /// when null — pass a custom <see cref="IPermitCoreTransport"/> only for testing outside Unity.</param>
        /// <param name="enableOfflineCache">Cache a signed grace-cache token to local disk so
        /// Validate/Activate can fall back to a cryptographically-verified last-known-good result
        /// when the server is unreachable. Requires independently configured trustedPublicKeys.</param>
        /// <param name="cacheDirectory">Where the offline cache and HWID seed files are written.
        /// Defaults to the system temp directory — pass Application.persistentDataPath from Unity
        /// for the idiomatic, per-app-safe location.</param>
        public PermitCoreClient(
            string baseUrl,
            IPermitCoreTransport transport = null,
            bool enableOfflineCache = true,
            string cacheDirectory = null,
            int timeoutSeconds = 10,
            string[] trustedPublicKeys = null,
            string deviceId = null,
            int maxRetries = 2)
        {
            if (timeoutSeconds <= 0) throw new ArgumentOutOfRangeException(nameof(timeoutSeconds));
            if (maxRetries < 0 || maxRetries > 5) throw new ArgumentOutOfRangeException(nameof(maxRetries));
            _maxRetries = maxRetries;
            _baseUrl = (baseUrl ?? string.Empty).TrimEnd('/');
            _transport = transport ?? CreateDefaultTransport();
            _enableCache = enableOfflineCache;
            _cacheDirectory = cacheDirectory ?? Path.GetTempPath();
            _timeoutSeconds = timeoutSeconds;
            _trustedPublicKeys = trustedPublicKeys == null ? new string[0] : (string[])trustedPublicKeys.Clone();
            _deviceId = deviceId;
        }

        // Only this one seam is conditionally compiled — everywhere else in this file is plain,
        // portable C# with no #if at all. Inside Unity (UNITY_5_3_OR_NEWER is defined by every
        // Unity Editor/player build automatically), `new PermitCoreClient(url)` works with zero
        // extra arguments, using UnityWebRequestTransport. Outside Unity (this SDK's own test
        // suite, or any other .NET host embedding just the portable core), a transport must be
        // passed explicitly — there's no meaningful "default" HTTP client to assume there.
#if UNITY_5_3_OR_NEWER
        private static IPermitCoreTransport CreateDefaultTransport() => new UnityWebRequestTransport();
#else
        private static IPermitCoreTransport CreateDefaultTransport() =>
            throw new InvalidOperationException(
                "No IPermitCoreTransport was provided and no default is available outside Unity — " +
                "pass one explicitly (e.g. new PermitCoreClient(url, new UnityWebRequestTransport())).");
#endif

        /// <summary>Generates this device's default hardware fingerprint (file-seed based —
        /// works identically on every platform and outside Unity). On mobile/console, prefer
        /// <see cref="UnityHardwareId.Get"/> (SystemInfo.deviceUniqueIdentifier) instead.</summary>
        public string GetHardwareId() => HardwareId.GetHardwareId(_cacheDirectory);

        // ── Validate ─────────────────────────────────────────────────────────────────────────

        /// <summary>Validates a license key. Does NOT consume an activation slot. version is
        /// optional — lets the server enforce MinVersion/MaxVersion restrictions. expectedProductId
        /// is optional — when set, the server rejects (LicenseResult.ErrorCode == "WrongProduct")
        /// unless this key belongs to that exact product; without it, any active key for the
        /// caller's tenant validates successfully regardless of which product it was issued for.
        /// Falls back to the local disk cache when the server is unreachable, as long as the
        /// license has an offline grace period configured. Never throws — a network failure and a
        /// rejected key both come back as a LicenseResult with IsValid == false.</summary>
        public async Task<LicenseResult> ValidateAsync(string licenseKey, string version = null, string expectedProductId = null)
        {
            var body = new Dictionary<string, object> { ["licenseKey"] = licenseKey };
            if (!string.IsNullOrEmpty(version)) body["version"] = version;
            if (!string.IsNullOrEmpty(expectedProductId)) body["expectedProductId"] = expectedProductId;

            if (_enableCache && _trustedPublicKeys.Length > 0) body["deviceId"] = EffectiveDeviceId();
            var resp = await PostAsync("api/v1/validate", body);
            if (resp.StatusCode >= 300 && resp.StatusCode < 500) return RejectedLicense(resp);
            if (!resp.Success && resp.StatusCode >= 200 && resp.StatusCode < 300) return InvalidLicenseResponse();
            if (!resp.Success || resp.StatusCode >= 500)
                return LoadCache(licenseKey, EffectiveDeviceId(), expectedProductId) ?? OfflineUnreachable();

            var result = ParseLicenseResult(resp.Body);
            if (result.IsValid) await SaveCacheAsync(licenseKey, result, EffectiveDeviceId(), expectedProductId);
            return result;
        }

        /// <summary>Validates AND activates the key on this device. Call only once per
        /// installation — use ValidateAsync on every later launch. deviceId defaults to
        /// GetHardwareId() when null/empty. version and expectedProductId are optional, same
        /// meaning as Validate's.</summary>
        public async Task<LicenseResult> ActivateAsync(string licenseKey, string deviceId = null, string deviceName = null, string version = null, string expectedProductId = null)
        {
            string hwid = EffectiveDeviceId(deviceId);

            var nonceResp = await GetAsync("api/v1/nonce");
            if (nonceResp.StatusCode >= 300 && nonceResp.StatusCode < 500) return RejectedLicense(nonceResp);
            if (!nonceResp.Success && nonceResp.StatusCode >= 200 && nonceResp.StatusCode < 300) return InvalidLicenseResponse();
            if (!nonceResp.Success || nonceResp.StatusCode >= 500)
                return LoadCache(licenseKey, hwid, expectedProductId, true) ?? OfflineUnreachable(); // [S-Continuity]

            string nonce;
            try { nonce = Json.GetString(Json.Parse(nonceResp.Body) as Dictionary<string, object>, "nonce"); }
            catch { return InvalidLicenseResponse(); }
            if (string.IsNullOrWhiteSpace(nonce)) return InvalidLicenseResponse();

            var body = new Dictionary<string, object> { ["licenseKey"] = licenseKey, ["deviceId"] = hwid, ["nonce"] = nonce };
            if (!string.IsNullOrEmpty(deviceName)) body["deviceName"] = deviceName;
            if (!string.IsNullOrEmpty(version)) body["version"] = version;
            if (!string.IsNullOrEmpty(expectedProductId)) body["expectedProductId"] = expectedProductId;

            var resp = await PostAsync("api/v1/activate", body);
            if (resp.StatusCode >= 300 && resp.StatusCode < 500) return RejectedLicense(resp);
            if (!resp.Success && resp.StatusCode >= 200 && resp.StatusCode < 300) return InvalidLicenseResponse();
            if (!resp.Success || resp.StatusCode >= 500)
                return LoadCache(licenseKey, hwid, expectedProductId, true) ?? OfflineUnreachable();

            var result = ParseLicenseResult(resp.Body);
            if (result.IsValid) await SaveCacheAsync(licenseKey, result, hwid, expectedProductId, true);
            return result;
        }

        // Online-only prepaid credits. Consume belongs on a backend/dedicated server.
        public Task<CreditResult> GetCreditBalanceAsync(string licenseKey) =>
            CreditRequestAsync("api/v1/credits/balance?licenseKey=" + Uri.EscapeDataString(licenseKey), null, null);

        public Task<CreditResult> ConsumeCreditsAsync(string licenseKey, long amount, string idempotencyKey, string apiKey, string reason = null)
        {
            if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Contains("\r") || apiKey.Contains("\n"))
                return Task.FromResult(CreditResult.Failure("invalid_request"));
            var body = new Dictionary<string, object> { ["licenseKey"] = licenseKey, ["amount"] = amount, ["idempotencyKey"] = idempotencyKey };
            if (reason != null) body["reason"] = reason;
            return CreditRequestAsync("api/v1/credits/consume", body, apiKey);
        }

        // Backend/dedicated server only. Never put a grant key in a game export.
        public Task<CreditResult> GrantCreditsAsync(string licenseKey,long amount,string idempotencyKey,string apiKey,string reason=null)
        {
            if(InvalidGrantKey(apiKey))return Task.FromResult(CreditResult.Failure("invalid_request"));
            var body=new Dictionary<string,object>{{"licenseKey",licenseKey},{"amount",amount},{"idempotencyKey",idempotencyKey}};if(reason!=null)body["reason"]=reason;
            return CreditRequestAsync("api/v1/credits/grant",body,apiKey);
        }
        public Task<CreditResult> ReverseCreditGrantAsync(string licenseKey,string idempotencyKey,string apiKey) => InvalidGrantKey(apiKey)?Task.FromResult(CreditResult.Failure("invalid_request")):CreditRequestAsync("api/v1/credits/grant/reverse",new Dictionary<string,object>{{"licenseKey",licenseKey},{"idempotencyKey",idempotencyKey}},apiKey);
        private static bool InvalidGrantKey(string key) => string.IsNullOrWhiteSpace(key)||key.Contains("\r")||key.Contains("\n");
        public async Task<TopUpReferenceResult> CreateTopUpReferenceAsync(string licenseKey,string apiKey)
        {
            if(InvalidGrantKey(apiKey))return new TopUpReferenceResult{ErrorCode="invalid_request"};
            try{
                if(!(_transport is IPermitCoreHeaderTransport headers))return new TopUpReferenceResult{ErrorCode="transport_headers_unsupported"};
                var response=await headers.PostWithHeadersAsync(_baseUrl+"/api/v1/credits/topup-reference",Json.Serialize(new Dictionary<string,object>{{"licenseKey",licenseKey}}),_timeoutSeconds,new Dictionary<string,string>{{"X-Api-Key",apiKey}});
                var data=Json.Parse(response.Body) as Dictionary<string,object>;
                if(!response.Success||response.StatusCode<200||response.StatusCode>=300)return new TopUpReferenceResult{ErrorCode=data!=null&&data.TryGetValue("errorCode",out var error)&&error is string?(string)error:response.StatusCode>=300&&response.StatusCode<500?"http_error":"request_failed"};
                if(data==null||!data.TryGetValue("reference",out var raw)||!(raw is string reference)||!System.Text.RegularExpressions.Regex.IsMatch(reference,"^pctu_[a-f0-9]{64}$")||!data.TryGetValue("expiresAt",out var expiry)||!(expiry is string expires))return new TopUpReferenceResult{ErrorCode="invalid_response"};
                return new TopUpReferenceResult{Reference=reference,ExpiresAt=expires};
            }catch{return new TopUpReferenceResult{ErrorCode="request_failed"};}
        }

        private async Task<CreditResult> CreditRequestAsync(string path, Dictionary<string, object> body, string apiKey)
        {
            try
            {
                TransportResponse response;
                if (body == null) response = await GetAsync(path);
                else if (_transport is IPermitCoreHeaderTransport headers)
                    response = await headers.PostWithHeadersAsync(_baseUrl + "/" + path, Json.Serialize(body), _timeoutSeconds,
                        new Dictionary<string, string> { ["X-Api-Key"] = apiKey });
                else return CreditResult.Failure("transport_headers_unsupported");
                var data = Json.Parse(response.Body) as Dictionary<string, object>;
                if (!response.Success || response.StatusCode < 200 || response.StatusCode >= 300)
                    return CreditResult.Failure(data != null && data.TryGetValue("errorCode", out var error) && error is string ? (string)error : response.StatusCode >= 300 && response.StatusCode < 500 ? "http_error" : "request_failed");
                if (data == null || !data.TryGetValue("allowed", out var allowed) || !(allowed is bool)) return CreditResult.Failure("invalid_response");
                var exact = new Dictionary<string, long>();
                foreach (var field in new[] { "remaining", "allowanceRemaining", "topUpRemaining" })
                {
                    if (!data.TryGetValue(field, out var number) || !(number is double) || !CreditInteger(response.Body, field, out var value))
                        return CreditResult.Failure("invalid_response");
                    exact[field] = value;
                }
                return new CreditResult { Allowed = (bool)allowed, Remaining = exact["remaining"],
                    AllowanceRemaining = exact["allowanceRemaining"], TopUpRemaining = exact["topUpRemaining"],
                    PeriodEndsAt = data.TryGetValue("periodEndsAt", out var end) ? end as string : null,
                    Replayed = data.TryGetValue("replayed", out var replay) && replay is bool flag && flag,
                    ErrorCode = data.TryGetValue("errorCode", out var code) ? code as string : null };
            }
            catch { return CreditResult.Failure("request_failed"); }
        }

        private static bool CreditInteger(string json, string field, out long value)
        {
            value = 0; var count = 0;
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(json, "\"(remaining|allowanceRemaining|topUpRemaining)\"\\s*:\\s*(-?(?:0|[1-9][0-9]*))(?=\\s*[,}])"))
            {
                if (match.Groups[1].Value != field) continue;
                count++;
                if (!long.TryParse(match.Groups[2].Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out value)) return false;
            }
            return count == 1;
        }

        // ── Meter ────────────────────────────────────────────────────────────────────────────

        /// <summary>Records a usage event for metered billing. Returns true if the event was
        /// recorded on the server, false on any failure (network error, or the server rejecting
        /// the event) — never throws.</summary>
        public async Task<bool> MeterAsync(string licenseKey, string eventName, int quantity = 1, Dictionary<string, object> meta = null)
        {
            var body = new Dictionary<string, object>
            {
                ["licenseKey"] = licenseKey,
                ["eventName"] = eventName,
                ["quantity"] = quantity <= 0 ? 1 : quantity,
            };
            if (meta != null) body["meta"] = meta;

            try {
                var resp = await PostAsync("api/v1/meter", body);
                if (!resp.Success) return false;
                var data = Json.Parse(resp.Body) as Dictionary<string, object>;
                return data != null && data.TryGetValue("recorded", out var recorded) && recorded is bool value && value;
            } catch { return false; }
        }

        // ── Floating licenses ────────────────────────────────────────────────────────────────

        public Task<FloatingSession> CheckoutAsync(string licenseKey, string deviceId = null, string deviceName = null)
        {
            var body = new Dictionary<string, object> { ["licenseKey"] = licenseKey, ["deviceId"] = string.IsNullOrEmpty(deviceId) ? GetHardwareId() : deviceId };
            if (!string.IsNullOrEmpty(deviceName)) body["deviceName"] = deviceName;
            return FloatingRequestAsync("checkout", body);
        }

        public Task<FloatingSession> HeartbeatAsync(string sessionToken)
            => FloatingRequestAsync("heartbeat", new Dictionary<string, object> { ["sessionToken"] = sessionToken });

        // Portal OTP/account requirements remain authoritative. This is key-only removal.
        public async Task<bool> DeactivateAsync(string tenantSlug, string licenseKey, string activationId)
        {
            try { File.Delete(CachePath(licenseKey)); } catch { }
            try {
                var response = await PostAsync("api/v1/portal/" + Uri.EscapeDataString(tenantSlug) + "/deactivate",
                    new Dictionary<string, object> { ["licenseKey"] = licenseKey, ["activationId"] = activationId });
                return response.Success && response.StatusCode == 204;
            } catch { return false; }
        }

        public async Task<bool> TryCheckinAsync(string sessionToken)
        {
            try {
                var response = await PostAsync("api/v1/float/checkin", new Dictionary<string, object> { ["sessionToken"] = sessionToken });
                return response.Success && response.StatusCode == 204;
            } catch { return false; }
        }

        public async Task CheckinAsync(string sessionToken) { await TryCheckinAsync(sessionToken); }

        private static FloatingSession FloatingFailure() => new FloatingSession {
            ErrorCode = "RequestFailed", Message = "Cannot complete floating request.", Success = false
        };

        private async Task<FloatingSession> FloatingRequestAsync(string operation, Dictionary<string, object> body)
        {
            try {
                var response = await PostAsync("api/v1/float/" + operation, body);
                if (!response.Success) return FloatingFailure();
                var data = Json.Parse(response.Body) as Dictionary<string, object>;
                if (data == null || !data.TryGetValue("success", out var success) || !(success is bool)) return FloatingFailure();
                foreach (var field in new[] { "sessionToken", "expiresAt", "message", "errorCode" })
                    if (data.TryGetValue(field, out var value) && value != null && !(value is string)) return FloatingFailure();
                var result = FloatingSession.FromJson(data);
                if (!result.Success) {
                    result.SessionToken = null; result.ExpiresAt = null;
                    if (string.IsNullOrEmpty(result.ErrorCode)) result.ErrorCode = "FloatingDenied";
                    return result;
                }
                if (string.IsNullOrWhiteSpace(result.SessionToken) || string.IsNullOrWhiteSpace(result.ExpiresAt)) return FloatingFailure();
                result.ErrorCode = null; return result;
            } catch { return FloatingFailure(); }
        }

        // ── Offline tokens (pure local verification — see OfflineVerification) ─────────────────

        public static OfflineTokenResult VerifyOfflineToken(string token, string publicKeyBase64Spki)
            => OfflineVerification.VerifyOfflineToken(token, publicKeyBase64Spki);

        public static GraceCacheResult VerifyGraceCacheToken(string token, string publicKeyBase64Spki)
            => OfflineVerification.VerifyGraceCacheToken(token, publicKeyBase64Spki);

        /// <summary>Verify configured trust and persist only the original signed token.</summary>
        public OfflineTokenResult ActivateOffline(string token, string deviceId = null, string expectedProductId = null)
        {
            var id = EffectiveDeviceId(deviceId);
            var result = TrustedOfflineToken(token, id, expectedProductId);
            if (result.IsValid && _enableCache)
            {
                try
                {
                    Directory.CreateDirectory(_cacheDirectory);
                    File.WriteAllText(OfflineCachePath(id), Json.Serialize(new Dictionary<string, object> { ["token"] = token }));
                }
                catch { /* Disk failure does not invalidate a verified token. */ }
            }
            return result;
        }

        /// <summary>Re-verify the original token and context on every read.</summary>
        public OfflineTokenResult ValidateOffline(string deviceId = null, string expectedProductId = null)
        {
            if (!_enableCache) return new OfflineTokenResult { Message = "Offline caching is disabled." };
            try
            {
                var id = EffectiveDeviceId(deviceId);
                var entry = Json.Parse(File.ReadAllText(OfflineCachePath(id))) as Dictionary<string, object>;
                return TrustedOfflineToken(Json.GetString(entry, "token"), id, expectedProductId);
            }
            catch { return new OfflineTokenResult { Message = "No trusted offline activation found." }; }
        }

        private OfflineTokenResult TrustedOfflineToken(string token, string deviceId, string expectedProductId)
        {
            foreach (var pin in _trustedPublicKeys)
            {
                var result = VerifyOfflineToken(token, pin);
                var p = result.Payload;
                if (result.IsValid && p != null && !string.IsNullOrWhiteSpace(p.DeviceId) &&
                    string.Equals(p.DeviceId.Trim(), deviceId, StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrEmpty(expectedProductId) || string.Equals(p.ProductId, expectedProductId, StringComparison.OrdinalIgnoreCase))) return result;
            }
            return new OfflineTokenResult { Message = "Offline token trust or context check failed." };
        }

        /// <summary>Asks the server to verify a token AND check its revocation status. Requires
        /// network — use the static VerifyOfflineToken for pure offline verification.</summary>
        public async Task<OfflineTokenResult> VerifyOfflineOnlineAsync(string token)
        {
            var resp = await PostAsync("api/v1/offline/verify", new Dictionary<string, object> { ["token"] = token });
            if (!resp.Success) return new OfflineTokenResult { IsValid = false, Message = "Cannot reach license server." };
            var data = Json.Parse(resp.Body) as Dictionary<string, object>;
            return new OfflineTokenResult { IsValid = Json.GetBool(data, "isValid"), Message = Json.GetString(data, "message") ?? "" };
        }

        // ── HTTP helpers ─────────────────────────────────────────────────────────────────────

        private Task<TransportResponse> GetAsync(string path) => SendAsync(path, null);
        private Task<TransportResponse> PostAsync(string path, Dictionary<string, object> body) => SendAsync(path, Json.Serialize(body));

        private async Task<TransportResponse> SendAsync(string path, string body)
        {
            var safe = body == null && (path == "api/v1/nonce" || path.EndsWith("/public-key", StringComparison.Ordinal)) ||
                body != null && (path == "api/v1/validate" || path == "api/v1/float/heartbeat");
            for (var attempt = 0; ; attempt++)
            {
                TransportResponse response;
                try
                {
                    response = HttpResult(body == null
                        ? await _transport.GetAsync($"{_baseUrl}/{path}", _timeoutSeconds)
                        : await _transport.PostAsync($"{_baseUrl}/{path}", body, _timeoutSeconds));
                }
                catch { response = new TransportResponse(false, 0, "Cannot reach license server."); }
                if (!safe || attempt >= _maxRetries || !(response.StatusCode == 0 || response.StatusCode >= 500)) return response;
                await Task.Delay(Math.Min(250 * (1 << attempt), 2000));
            }
        }

        private static TransportResponse HttpResult(TransportResponse response) => response.StatusCode >= 300
            ? new TransportResponse(false, response.StatusCode, response.Body) : response;

        private static LicenseResult InvalidLicenseResponse() => new LicenseResult
            { ErrorCode = "InvalidResponse", Message = "Invalid response from server." };

        private static LicenseResult ParseLicenseResult(string json)
        {
            try
            {
                var data = Json.Parse(json) as Dictionary<string, object>;
                if (data == null || !data.TryGetValue("isValid", out var valid) || !(valid is bool) ||
                    (data.TryGetValue("errorCode", out var code) && code != null && !(code is string))) return InvalidLicenseResponse();
                var result = LicenseResult.FromJson(data);
                result.IsOffline = false;
                if (!result.IsValid) result.OfflineCacheToken = null;
                return result;
            }
            catch { return InvalidLicenseResponse(); }
        }

        private static LicenseResult RejectedLicense(TransportResponse response)
        {
            LicenseResult result;
            try { result = LicenseResult.FromJson(Json.Parse(response.Body) as Dictionary<string, object>); }
            catch { result = new LicenseResult(); }
            result.IsValid = false;
            result.IsOffline = false;
            result.OfflineCacheToken = null;
            if (string.IsNullOrEmpty(result.ErrorCode)) result.ErrorCode = "HttpError";
            if (string.IsNullOrEmpty(result.Message)) result.Message = $"HTTP {response.StatusCode}.";
            return result;
        }

        private static LicenseResult OfflineUnreachable() =>
            new() { IsValid = false, Message = "Cannot reach license server.", ErrorCode = "RequestFailed", IsOffline = true };

        // ── Offline grace cache (pc_grace_v1) — save on success, load on network failure ───────

        private string EffectiveDeviceId(string deviceId = null) =>
            (string.IsNullOrWhiteSpace(deviceId) ? (string.IsNullOrWhiteSpace(_deviceId) ? GetHardwareId() : _deviceId) : deviceId).Trim().ToLowerInvariant();

        private GraceCachePayload TrustedGraceToken(string token, string licenseKey, string deviceId, string expectedProductId, bool activation)
        {
            foreach (var pin in _trustedPublicKeys)
            {
                var result = VerifyGraceCacheToken(token, pin);
                var p = result.Payload;
                if (!result.IsValid || p == null || !p.IsValid || p.LicenseKeySha256 != HardwareId.HashRawId(licenseKey) ||
                    string.IsNullOrEmpty(p.ProductId) ||
                    (!string.IsNullOrEmpty(expectedProductId) && !string.Equals(p.ProductId, expectedProductId, StringComparison.OrdinalIgnoreCase)) ||
                    (p.DeviceId != null && !string.Equals(p.DeviceId.Trim(), deviceId, StringComparison.OrdinalIgnoreCase)) ||
                    ((activation || p.NodeLocked != false) && (p.DeviceActivated != true || string.IsNullOrWhiteSpace(p.DeviceId)))) continue;
                return p;
            }
            return null;
        }

        private Task SaveCacheAsync(string licenseKey, LicenseResult result, string deviceId, string expectedProductId, bool activation = false)
        {
            if (!_enableCache || string.IsNullOrEmpty(result.OfflineCacheToken)) return Task.CompletedTask;
            try
            {
                if (TrustedGraceToken(result.OfflineCacheToken, licenseKey, deviceId, expectedProductId, activation) == null) return Task.CompletedTask;
                Directory.CreateDirectory(_cacheDirectory);
                File.WriteAllText(CachePath(licenseKey), Json.Serialize(new Dictionary<string, object> { ["token"] = result.OfflineCacheToken }));
            }
            catch { /* Cache failure never blocks the online response. */ }
            return Task.CompletedTask;
        }

        private LicenseResult LoadCache(string licenseKey, string deviceId, string expectedProductId, bool activation = false)
        {
            if (!_enableCache) return null;
            try
            {
                var entry = Json.Parse(File.ReadAllText(CachePath(licenseKey))) as Dictionary<string, object>;
                var p = TrustedGraceToken(Json.GetString(entry, "token"), licenseKey, deviceId, expectedProductId, activation);
                if (p == null) return null;
                return new LicenseResult
                {
                    IsValid = true, ProductId = p.ProductId, NodeLocked = p.NodeLocked == true,
                    ProductName = p.ProductName, RemainingActivations = p.RemainingActivations,
                    ExpiresAt = p.ExpiresAt, Features = p.Features, IsOffline = true,
                    Message = $"Offline mode — valid until {p.ValidUntil} (cryptographically verified)",
                };
            }
            catch { return null; }
        }

        private string CachePath(string licenseKey) => Path.Combine(_cacheDirectory, ".permitcore_cache_v2_" + HardwareId.HashRawId(licenseKey));
        private string OfflineCachePath(string deviceId) => Path.Combine(_cacheDirectory, ".permitcore_offline_v2_" + HardwareId.HashRawId(deviceId));
    }
}
