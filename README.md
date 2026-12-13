# PermitCore Unity SDK

Start here: [create a product, integrate licensing and publish your Store](https://permitcore.dev/docs/getting-started).

Language reference: [installation, requirements and SDK usage](https://permitcore.dev/docs/sdks/unity).
This guide and the public reference describe SDK 2.2.0; check the platform requirements before choosing a build target.

Official Unity client for [PermitCore](https://permitcore.dev) license management.

**Requirements:** Unity 2021.2+ (.NET Standard 2.1 API Compatibility Level, the default since
that version). Zero external/third-party package dependencies — no Newtonsoft.Json. The package
does declare one dependency on Unity's own **built-in `UnityWebRequest` module**
(`com.unity.modules.unitywebrequest`, bundled with every Editor install, not fetched from any
registry) — installing the SDK via UPM auto-enables it, so this only matters if you're adding the
SDK's `Runtime/` files manually rather than through Package Manager; in that case enable "Unity
Web Request" yourself under **Package Manager → Packages: Built-in** if you hit
`CS1069`/"type forwarded to assembly UnityEngine.UnityWebRequestModule". Works on
Windows/macOS/Linux standalone, mobile, and consoles. **WebGL note** below.

---

## Installation

Listed on [OpenUPM](https://openupm.com/packages/com.permitcore.sdk/) (`com.permitcore.sdk`) —
the simplest option if you have the [openupm-cli](https://openupm.com/docs/getting-started-cli.html)
installed:

```
openupm add com.permitcore.sdk
```

Or, published as a real, tagged git package — Unity Package Manager's git-URL install works
directly:

**Window → Package Manager → + → Install package from git URL...**
```
https://github.com/permitCore-spec/permitcore-sdk-unity.git#v1.2.2
```

Working from a local source ZIP instead (Admin panel → SDKs, or `GET /api/sdks/unity`)?

1. Download the SDK.
2. Extract it anywhere outside your project's `Assets/` folder (e.g. a sibling `Packages/`
   folder, or anywhere on disk).
3. In Unity: **Window → Package Manager → + → Install package from disk...** → select the
   extracted folder's `package.json`.

Or, for a local (non-UPM) install: copy the `Runtime/` folder's contents directly into your
`Assets/` folder — it has no dependency on being loaded as a package.

---

## Quick start

```csharp
using PermitCore;
using UnityEngine;

public class LicenseGate : MonoBehaviour
{
    private PermitCoreClient _client;

    async void Start()
    {
        _client = new PermitCoreClient("https://api.permitcore.dev");
        var result = await _client.ValidateAsync("PERMIT-XXXX-XXXX-XXXX-XXXX");

        if (!result.IsValid)
        {
            Debug.LogError("License invalid: " + result.Message);
            return;
        }

        if (result.HasFeature("pro"))
            EnableProFeatures();
    }
}
```

`ValidateAsync`/`ActivateAsync` never throw for a rejected key or a network failure — both come
back as a `LicenseResult` with `IsValid == false`, so there's only one branch to check.

**Product scoping** (added 1.1.0): `/validate` and `/activate` find a key purely by the key itself
— by default, any active key belonging to your tenant validates successfully, regardless of which
of your products it was actually issued for. If your app should only accept keys issued for *this*
product, either check `result.ProductId` yourself, or pass the optional `expectedProductId`
parameter and let the server reject a mismatch for you (`result.ErrorCode == "WrongProduct"`). Find
your product's ID in the Admin panel under Products (or on a license's own detail page) — both now
show it with a copy button.

---

## Activate (call once per installation)

```csharp
var result = await _client.ActivateAsync(
    "PERMIT-XXXX-XXXX-XXXX-XXXX",
    deviceId: null,                    // auto-generated when omitted — see Hardware ID below
    deviceName: SystemInfo.deviceName,
    version: Application.version,      // optional — enforces minVersion/maxVersion on the license
    expectedProductId: null);          // optional — reject a key issued for a different product

if (!result.IsValid)
    Debug.LogError("Activation failed: " + result.Message);
```

Call `ActivateAsync` **once** per installation; use `ValidateAsync` on every subsequent launch.

---

## Metered billing

```csharp
await _client.MeterAsync(licenseKey, "level_completed");

await _client.MeterAsync(licenseKey, "export", quantity: 5,
    meta: new Dictionary<string, object> { ["format"] = "png" });
```

---

## Floating licenses

```csharp
var session = await _client.CheckoutAsync(licenseKey);
if (!session.Success) { Debug.LogError("No seats available: " + session.Message); return; }

// Heartbeat every 4-5 minutes (e.g. from a coroutine or InvokeRepeating)
await _client.HeartbeatAsync(session.SessionToken);

// On quit / logout
await _client.CheckinAsync(session.SessionToken);
```

---

## Offline activation and grace — SDK 2 migration

Configure trusted tenant **ECDSA P-256 SPKI/base64 public keys** in your application before using
offline mode. Obtain `publicKey` from `GET /api/v1/{tenantSlug}/public-key` while connected to
your verified API origin, review it as the vendor, and distribute it in trusted application
configuration. It is public; the signing **private key must never ship to customers**. Do not
read trust keys from an editable license/cache file. Missing pins disable cached authorization;
online validation/activation continue to work. Registry publication and hosted release gates must be recorded separately from source
availability. Earlier 1.x cached-key/decoded-payload behavior is
not a secure substitute for this migration.

Signed grace tokens bind the exact license key SHA-256, the checked product (including the
requested covered bundle member), and optional normalized device ID. Offline activation and
node-locked validation also require signed evidence of an existing device activation. Validation
never allocates a seat. A removed device cannot refresh activation evidence; an already-issued
proof remains usable until its signed deadline. Provide the same configured device ID on every
launch when using custom device identities. IDs are trimmed and compared without case.

The client stores **only the original signed token** and re-verifies signature, version,
deadline and context on every cache read. Legacy `.permitcore_cache_*` and decoded offline files
are ignored. New filenames are `.permitcore_cache_v2_<full lowercase SHA-256 of license key>` and
`.permitcore_offline_v2_<full lowercase SHA-256 of normalized device ID>`. Choose a private,
application-specific cache directory. Defaults retain the platform SDK location: .NET local
application data; Python/Go home; Node/Java/C++/PHP system temp; Unity its configured directory
(or temp). Hardware seed generation retains its existing SDK behavior.

Manual offline helpers are **instance methods** using configured trust; they no longer accept a
public key argument. .NET helpers were static; Go helpers were package functions; C++ persisted
validation was static. Raw `VerifyOfflineToken` / `verifyOfflineToken` / `verify_offline_token`
and grace-verification primitives still accept an explicit key, without establishing its trust.
Pass the expected product for product pinning. Legacy original signed manual tokens can still
verify with a trusted key, but product-pinned use requires a newly issued token with `productId`.

Keep active and approved previous public keys in the configured list during deliberate rotation.
Removing a compromised pin requires an application/configuration update. Offline verification
cannot discover revocations, server-side device removal or payment changes while disconnected.
It does not stop local clock manipulation or application patching. Grace uses signed `validUntil`,
manual tokens use signed `expiresAt`; Store paid-through/payment-grace caps are not extended.
Online HTTP rejection remains authoritative; only network/5xx outages use grace fallback.

```csharp
var client = new PermitCoreClient("https://api.permitcore.dev",
    cacheDirectory: Application.persistentDataPath,
    trustedPublicKeys: new[] { trustedTenantPublicKey },
    deviceId: stableDeviceId);
var first = client.ActivateOffline(token, expectedProductId: productId);
var later = client.ValidateOffline(expectedProductId: productId);
var onlineOrGrace = await client.ValidateAsync(licenseKey, expectedProductId: productId);
```

[Full SDK migration and offline setup](https://permitcore.dev/docs/offline-licensing).

## LicenseResult reference

| Field | Type | Description |
|---|---|---|
| `IsValid` | `bool` | True if the license is active and valid |
| `ProductName` | `string` | Product the license belongs to |
| `RemainingActivations` | `int?` | Activation slots remaining |
| `ExpiresAt` | `string` | ISO 8601 expiry date, null = perpetual |
| `Features` | `List<string>` | Feature flag list, e.g. `["export", "api"]` |
| `CustomFields` | `Dictionary<string,string>` | Arbitrary key/value metadata set on the license |
| `IsTrial` | `bool` | True for trial licenses |
| `TrialDaysRemaining` | `int?` | Days until trial expires |
| `NodeLocked` | `bool` | True if bound to a specific device |
| `OfflineGraceDays` | `int?` | How many days the cache is valid |
| `MinVersion` / `MaxVersion` | `string` | Version enforcement bounds |
| `VendorWarning` | `string` | Non-fatal message from the vendor |
| `Message` | `string` | Reason when `IsValid == false` |
| `IsOffline` | `bool` | True when result came from local cache |
| `ErrorCode` | `string` | Stable, machine-readable failure reason (e.g. `"NotFound"`, `"SeatsExhausted"`, `"WrongProduct"`) |
| `ProductId` | `string` | Stable ID of the product this license belongs to. Always present when a license was found, even without passing `expectedProductId` |

`HasFeature(string feature)` — case-insensitive feature check.

---

## Architecture note: why this SDK is structured the way it is

Everything except two small files (`UnityWebRequestTransport.cs` and the `UnityHardwareId`
helper alongside it) is plain, portable C# with **zero** `UnityEngine` dependency —
`IPermitCoreTransport` is the one seam between the portable request/response/crypto logic and
the actual network call. This is not incidental: it is what lets this SDK's own test suite
(`Tests~/`, xUnit, run via `dotnet test` against the exact same `.cs` files the shipped package
uses) exercise the JSON parser, the ECDSA P-256/SHA-256 offline-token verification, and the
HWID hashing directly, outside Unity, with zero Editor/license dependency.

**Honest scope of what has and hasn't been verified** (updated 2026-09-17): the portable core
passed all 10 shared cross-SDK cryptographic test vectors (`SDKs/test-vectors/vectors.json`) plus
a full live run against a real PermitCore API and a real, server-issued offline token (activate,
validate, meter, floating checkout/heartbeat/checkin, offline-token verify with a genuine tamper/
wrong-device/wrong-key rejection, and the offline grace-cache fallback with the server pulled
offline mid-test) — the same rigor as this project's Go SDK.

**Update — a real Unity Editor smoke test has now been run** (2026-09-17), closing this gap. The
full package (including `UnityWebRequestTransport.cs`) was compiled inside a real, licensed Unity
Editor (2022.3.21f1) with the demo project, then actually exercised in Play mode: license
activation, the task dashboard, and Free/Pro feature-gating all confirmed working live against the
real staging API. Three real bugs were found and fixed by this, not hypothetical:

1. **Missing built-in module dependency**: `Demos/unity/task-manager-pro/Packages/manifest.json`
   was missing `com.unity.modules.unitywebrequest` as a listed dependency, and this SDK's own
   `package.json` declared no dependency on it either, so a fresh install hit
   `CS1069`/"type forwarded to assembly UnityEngine.UnityWebRequestModule, not referenced" — Unity's
   built-in Web Request module isn't enabled by default in every project template. Fixed by
   declaring it in both `package.json` (so any UPM install auto-enables it) and the demo's
   `manifest.json`.
2. **`ConfigureAwait(false)` broke Unity's main-thread requirement**: `PermitCoreClient.cs`'s
   internal awaits all used `.ConfigureAwait(false)` — correct, idiomatic practice for a generic
   portable .NET library (and a no-op under the `Tests~/` xUnit runner, which has no
   `SynchronizationContext` anyway), but it explicitly disables Unity's own
   `SynchronizationContext` continuation-marshaling. In the real Editor this meant a chained
   `await` (e.g. the nonce fetch inside `ActivateAsync` before the actual activate POST) could
   resume off Unity's main thread, and the next `UnityWebRequest` construction then threw "Create
   can only be called from the main thread." Fixed by removing all 11 `.ConfigureAwait(false)`
   calls from `PermitCoreClient.cs` — verified both by re-running `Tests~/` (still 14/14 green) and
   by a real, successful live activation in the Editor afterward.
3. **Demo swallowed exceptions silently**: `TaskManagerProDemo.ActivateAsync`/`RefreshLicenseAsync`
   are called fire-and-forget (`_ = ActivateAsync();`, required since `OnGUI` isn't `async`) but had
   no `catch` block — an exception (like bug #2 above) vanished with zero UI feedback and zero
   Console output, since nothing ever observed the discarded `Task`'s exception. This is what made
   bug #2 nearly undiagnosable at first; fixed by adding a `catch` that surfaces the message in both
   the demo's own error UI and `Debug.LogError`.

IL2CPP AOT compilation on an actual built player (as opposed to the Editor's Mono/JIT Play mode)
remains unverified — a real, if lower-risk, gap for anyone shipping a release build rather than
testing in-Editor.

---

## Development

```bash
cd Tests~
dotnet test
```

Compiles the SDK's portable core (`Runtime/*.cs` minus `UnityWebRequestTransport.cs`) against a
current .NET SDK — a superset of the netstandard2.1 surface this code deliberately restricts
itself to — and runs the JSON parser round-trip tests, HWID hashing tests, and the shared
cross-SDK cryptographic vectors from `../test-vectors/vectors.json`.

## Store subscription payment status (1.2.0)

Online validate/activate results include `paymentStatus` (`active`, `past_due`, `unpaid`,
`canceled`, or null/empty for other licenses) and `isInGracePeriod`. Use the language's normal
field naming (`PaymentStatus`/`IsInGracePeriod`, `payment_status`/`is_in_grace_period`, or
camelCase). Show a card-update notice for `past_due` or `unpaid` while `isValid` is true.
Paid renewals extend the same key to Stripe's paid billing-period end. Default payment grace is
14 days from paid-through, configurable in Store settings and overridable per license.
Access expires at the grace deadline; an ended subscription revokes the license.

Signed offline cache tokens are capped at paid-through plus grace and refreshed on successful
online validation after payment. An offline cached result cannot discover a payment-state change;
reconnect for current payment metadata. The signed deadline remains authoritative offline.
## Admin dashboard sessions

The Admin dashboard uses a server-enforced 30-minute inactivity timeout and a five-minute warning.
Interactive browser activity, including keyboard shortcuts consumed by help dialogs, renews that session; background JWT refresh keeps its existing deadline.
Concurrent Admin sign-ins preserve the winning session; if Sign In asks you to retry, sign in again.
SDK license validation, activation, floating seats, metering and API-key authentication retain their
documented behavior. See [Admin session help](https://permitcore.dev/docs/admin).

PermitCore website analytics excludes internal/test traffic; this does not change SDK requests,
responses, offline validation or license processing. See the [Cookie Policy](https://permitcore.dev/cookies).

Website activation reporting is isolated to production background jobs. An analytics queue
outage does not change a successful SDK license-validation response.

Project website: [PermitCore](https://permitcore.dev/) — public directory links are in its
footer. [API and SDK documentation](https://permitcore.dev/docs).


Paddle credit-only subscription updates do not create or renew licenses or clear payment debt.
This server payment handling does not change any SDK API or wire format; all eight SDKs keep
the same entitlement behavior. See the [provider guide](https://permitcore.dev/docs/store#checkout-provider).


Admin payment settings show saved provider/mode and safe expandable event details. This does
not change SDK requests, responses, retries or entitlement behavior in any of the eight SDKs.
The [Store setup guide](https://permitcore.dev/docs/store#checkout-provider) explains configuration.

## HTTP failure handling — SDK 2.2.0

SDK 2.2.0 includes the earlier HTTP-authority fixes for validate/activate: a 4xx response
cannot return successful offline validation, even if a previously verified cache exists. Valid
server error codes are retained; empty, malformed or contradictory rejection bodies return
`HttpError`. A failed or interrupted rejection body does not erase a received HTTP status.
Network and 5xx unavailability can still use the existing cryptographically verified
cache within its signed deadline. Safe requests now use bounded retries as described below.

Check your registry for available versions; a source download and a published package are separate
distributions. Release acceptance and current availability are recorded in the public SDK documentation.
See [SDK availability and HTTP behavior](https://permitcore.dev/docs/sdks) for publication and environment acceptance; source availability is not a registry release.


## Floating sessions — SDK 2.2.0

SDK 2.2.0 includes the preceding HTTP-authority fixes and floating checkout,
heartbeat and release in all eight clients. Registry availability must be verified separately.

Methods: `CheckoutAsync / HeartbeatAsync / TryCheckinAsync / CheckinAsync` (in that order). Checkout sends the license key and device ID, plus an
optional device name, in a POST body. Omit the device ID to use the SDK hardware fingerprint.
Heartbeat sends the session token in a POST body. Keep tokens private and release the seat when
your application finishes; floating operations never use the offline license cache.

Checkout/heartbeat return a session with success=false and no token/expiry on failure.
Network, HTTP and malformed-response failures use `RequestFailed`. A business denial preserves
its server error code, or uses `FloatingDenied` when none is supplied. Only a successful response
with credentials grants a session. Check success before using its token.

The new boolean release method confirms only HTTP 204. False means release was not confirmed;
it does not prove the server kept the seat. The existing void/Task checkin method is best effort
and does not throw on transport failure. An unconfirmed release relies on server session expiry;
never fabricate a local seat or treat a cache as floating authorization.

Shared floating vectors and real loopback connection failures are included in the SDK suite.
Heartbeat may retry network/5xx failures under the bounded policy below. Checkout and checkin are sent once.


## Device removal and usage reporting — SDK 2.2.0

`DeactivateAsync(tenantSlug, licenseKey, activationId)` confirms device removal only on HTTP 204.
The activation ID identifies an existing activation of this license; obtain it through the
customer portal/admin activation list. The key stays in the POST body. The SDK attempts to remove
that key's local signed grace-cache entry when removal is attempted. This does not revoke
independently issued offline-activation tokens or make offline revocation immediate.

False means removal was not confirmed. This key-only call respects Portal policy: an OTP- or
account-protected portal requires its customer-facing flow. The SDK does not request or bypass
OTP/account authentication automatically. Network/HTTP failure returns false; no automatic retry.

`MeterAsync` returns boolean confirmation of a recorded usage event. Supply the license key,
event name, integer quantity (default 1) and optional metadata object. Quantities <=0 normalize
to 1. Nested JSON values and explicitly empty metadata objects are preserved; omitted metadata
remains absent. Only a successful HTTP response with JSON `recorded: true` confirms recording;
malformed, missing or string boolean fields return false. No offline cache or automatic retries
are used. False does not prove the server did not record a request whose response was lost;
blind retries can duplicate billing usage.

## Transport configuration — SDK 2.2.0

Use `new PermitCoreClient(url, timeoutSeconds: 10, maxRetries: 2)`; custom transports must honor the timeout, preserve any received HTTP status and disable redirects. WebGL requires Unity 2021.3+ for redirect protection; older WebGL fails closed. Portable tests do not certify Editor/IL2CPP/browser builds.

Default timeout is 10 seconds per attempt. Safe calls use up to two retries (three attempts),
with 250ms then 500ms backoff; `maxRetries` (idiomatic spelling varies) accepts 0–5 and zero disables retries.
Only validate, nonce/public-key GET and floating heartbeat may retry network/5xx failures.
Floating checkout, activation POST, metering, deactivation and checkin are never replayed automatically.
Activation's separate nonce GET may retry. No HTTP 3xx/4xx or malformed successful response retries.
SDK-owned transports disable redirects; configure the final HTTPS API URL directly.

Validate/activate preserve server error codes. Unclassified rejection is `HttpError`;
malformed successful license/nonce evidence is `InvalidResponse`; exhausted network/5xx
unavailability without a verified cache is `RequestFailed`. Known rejection and malformed
successful evidence never consult cached authorization. This does not loosen SDK 2 trusted-key,
signature, deadline or license/product/device verification. Optional DTO/schema edges can differ
by runtime; the shared contract covers the documented core fields. A timeout applies per attempt,
not to the complete multi-request operation; Python uses socket I/O timeouts and Unity delegates
to its adapter.


### Online offline-token status check

The optional server verification call uses `POST /api/v1/offline/verify` without an Admin
session. SDK 2.2.0 includes the tenant-scoped online verification behavior. Tracked revoked
tokens and compromised signing keys are rejected; valid vendor self-issued tokens need no
server record. Offline signature checks cannot discover later server revocation until the
application reconnects, and retain the signed expiry deadline.

### Floating lease authority

Use the returned `expiresAt` deadline (mapped to your language's result property), not a fixed
fifteen-minute timer. Checkout and heartbeat require the server. A grant is bounded by the
current license access deadline, including applicable post-expiry/Store payment grace and any
earlier entitlement end. Denied renewal grants no new authorization; stop protected work on a
failed renewal or expired lease. Revocation is checked on server requests, not pushed instantly.
Offline validation does not renew a floating seat. Coordinate processes that share a device ID,
and await confirmed checkin after work stops. See the [floating integration reference](https://permitcore.dev/docs/floating-licenses).

### Vendor signing-key recovery

Every plan, including Free, lets the tenant's CompanyAdmin export its own signing key in
Admin → Settings → Security → Business Continuity. This sensitive operation requires an Admin
session; an API key cannot export private signing material. Keep private keys in the vendor's
protected recovery system and give customer applications only independently trusted public keys.
Existing signed deadlines still apply. Export does not enable paid hosted offline activation,
change this SDK's verification rules, or deploy an independent issuer. Test recovery separately.

Account-data ZIP exports also include encrypted license inventory, IVs and the tenant encryption salt.
Keep your passphrase separately. The ZIP is a selected export, not a complete service backup;
version 3 includes customer/Store/payment records, platform Paddle checkout/event history, usage, access configuration and public key history. Recovery accepts older version 2 inventories, clears operational provider bindings and never reopens introductory-trial eligibility.
Original asset files, raw provider records and private signing keys still need separate recovery steps. See the
[exit plan](https://permitcore.dev/exit-plan) and test your migration independently.


Encryption/access boundary: the default Admin creation flow uses browser/passphrase encryption;
this SDK sends plaintext license keys over HTTPS for validation/activation. Store delivery and
optional escrow use server-managed access, including audited SuperAdmin escrow recovery. Native
browser crypto does not remove browser/deployment trust. Account exports can contain `store-order:`
references instead of decryptable Store keys; preserve delivered keys and matching recovery material.
Read the [workflow/access reference](https://permitcore.dev/docs/security#data-protection-promise).
SDK runtime, verification rules and package version are unchanged by this documentation update.


Operational scope: the [status page](https://permitcore.dev/status) is a database-connectivity
probe, not a complete SDK/license/payment flow test. Scheduled encrypted backups and operator
restore drills do not guarantee full app recovery. See [Security](https://permitcore.dev/security)
and the repository's `docs/SECURITY_OPERATIONS.md` for retention/reporting boundaries.
This documentation clarification leaves SDK runtime, wire behavior and package version unchanged.

### Account operations and hosted boundaries

Hosted connections require TLS1.2 or newer. Account recovery is a separate
control-plane operation: exports can contain confidential customer/payment data,
need the original recovery material, and do not restore operational provider
credentials automatically. See [account recovery](https://permitcore.dev/docs/account#recovery-package).
Keep private signing keys and management credentials out of customer applications.

Each vendor chooses Stripe or Paddle for its Store. Existing purchases retain
their original connection; checkout has no automatic provider fallback. See
[Store setup](https://permitcore.dev/docs/store#checkout-provider).

Staging and production share hosted account data. Use the intended API origin and
only authorized test accounts; isolated restore drills must use a separate database.
The status page and operational backups do not certify every licensing/payment
flow. Device history records observed successful online contact, not live presence.
Previously issued offline proofs retain their signed deadlines after device removal.
See [security and deployment](https://permitcore.dev/docs/security).

Documentation exports provide clickable contents and bookmarks. SDK examples still
need your own product, license, trusted configuration and application host flow.

## Active device capacity — SDK 2.2.0

All plan limits apply to total occupied device seats across the account, including test,
revoked and expired licenses and imported seats. Free: 50; Starter: 1,000; Professional:
10,000; Enterprise: unlimited. Active top-ups add capacity. Renewal and plan changes
do not reset usage. Existing devices keep their normal license validation rules when
capacity is exceeded; only new activations are blocked with `ActiveDeviceLimitReached`.
Same-device node-locked reactivation uses no additional seat. Confirmed device removal
or reset releases seats; already issued signed offline proof keeps its original deadline.
The legacy `PoolExhausted` code is deprecated and is no longer returned. All nine source SDKs
preserve the new code verbatim. See the release ledger for package publication and target-specific acceptance.


### Native Godot integration

PermitCore also provides a ninth official SDK, native Godot GDScript2.2.1. See the
[Godot reference](https://permitcore.dev/docs/sdks/godot) for installation, all shared
operations, trusted offline configuration and actual platform acceptance. This addition
has its own release channel. Existing release tags remain immutable; see the
registry ledger for the version currently published in each channel.


## Credits and BYOK

These online credit methods are included in this SDK source release. Check the registry release ledger before selecting a published version.
`getCreditBalance` (idiomatic spelling below) reads the online balance without an
API key and is safe in client applications. Consumption belongs on your developer
backend/dedicated server. **Never embed an API key in a shipped game, browser or
desktop build.** Pass the server API key explicitly per call; it is never placed in
the license/offline cache. Prefer a restricted `credits:consume` key.

```csharp
var balance = await client.GetCreditBalanceAsync(licenseKey);
// This line belongs on the developer backend/dedicated server only.
var debit = await client.ConsumeCreditsAsync(licenseKey, 5, jobId, serverApiKey, "image_render");
```

The typed result carries allowed, remaining, allowanceRemaining, topUpRemaining,
periodEndsAt, replayed and errorCode (idiomatic property names apply). Insufficient
credits are HTTP200 with `allowed=false` and `insufficient_credits`. Network, HTTP
and malformed-response failures never allow offline consumption. Credit calls make
one attempt; retry the same durable job idempotency key after an uncertain result.
A conflicting amount returns409. Proceed with paid work only when allowed is true.

Custom transports need `IPermitCoreHeaderTransport` for consume. Older custom transports return `transport_headers_unsupported`; the default UnityWebRequest transport supports headers per request.

BYOK uses the existing validated-license feature helper; these application functions
are illustrative placeholders, not SDK methods:

```csharp
if (result.HasFeature("byok")) UseCustomerProviderKey();
else await CallYourCreditConsumingBackend();
```

Keep provider keys on the appropriate customer/backend boundary. The fallback
backend consumes credits before running the paid action and durably tracks job
completion. See [developer HTTP, scope, migration and payment contract](../../docs/AI_CREDITS.md).


### Credit top-ups

`GrantCreditsAsync / ReverseCreditGrantAsync / CreateTopUpReferenceAsync` add online grant, reversal and top-up-reference operations.
Pass the server API key explicitly on each call; it is never cached. A `credits:grant`
key can call only those three operations. Grant/reverse require an enabled
`Credits:TopUpsEnabled` server; creating a grant key also requires scoped-key issuance.
Use one durable idempotency key per paid grant; repeat it after an uncertain response.
Refund reversal can leave negative credit debt, without revoking the software license.

**Server-side/backend or dedicated server only. Never embed or ship a grant key in
client software, browser code, a game, Unity/Godot export or desktop application.**
A top-up reference has separate reference/expiry/error fields; send it to the provider
checkout for an existing license. It grants no access by itself. These operations perform no automatic retries or offline fallback.
See the repository developer contract `docs/AI_CREDITS.md` for supported payment channels,
provider metadata fields, uniform target errors and rollout/rollback boundaries.


### Credit balance webhooks

The vendor's HTTPS backend can subscribe to `credits.balance_low` and
`credits.depleted`. Verify the existing webhook signature and deduplicate event IDs.
The payload contains license/product IDs, balance split, period end and threshold;
no license key, customer email, payment source or idempotency key. Customer balance
and recent activity are web-account features, not SDK methods. Existing credit
methods use the shared HTTP contract. Check the release ledger for publication status.
