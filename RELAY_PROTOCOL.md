# TeamToPhone Relay Protocol v1

This document is the shared contract for the Windows Host, Google Cloud Relay and Android app. Keep the three implementations in sync. No real company Teams data should be routed through a personal cloud project until the company's IT/security team has approved that flow.

## Transport

- Host connects outbound to wss://<relay-host>/v1/host.
- Android connects outbound to wss://<relay-host>/v1/device.
- TLS certificate and hostname validation are mandatory. No trust-all certificate callback is permitted.
- Host never opens an inbound Internet listener.
- Relay keeps live sockets and routing metadata in memory. It must not persist message bodies, encrypted envelopes, access tokens or pairing secrets.
- Host enrollment credential is a Relay control credential. Host stores it with Windows DPAPI (CurrentUser).
- Pairing secret is transferred out-of-band in the TTP1 invite and is never sent to Relay.

## Host enrollment

First Host connection:

    {"type":"host.register","protocol":1,"enrollmentToken":"<one-time enrollment token>"}

Relay response:

    {"type":"host.registered","hostId":"<stable id>","credential":"<long-lived host credential>"}

Subsequent connections:

    {"type":"host.resume","protocol":1,"hostId":"<stable id>","credential":"<host credential>"}

Relay response:

    {"type":"host.ready","hostId":"<stable id>"}

Relay must store only a password hash / keyed hash of the host credential. The one-time enrollment token must be disabled after successful registration.

After authentication, Host announces the active pair identifier (never the pair secret):

    {"type":"host.pairing.ready","protocol":1,"hostId":"<stable id>","pairId":"<pair id>"}

## Device invite and authentication

Host creates a random 128-bit-or-stronger pairId and random 256-bit pairSecret. The invite is:

    TTP1|<relay wss base URL>|<hostId>|<pairId>|<base64url pairSecret>

The invite is displayed by Host and copied manually to the trusted phone. A future UI may encode the exact same value as QR; it must not change the format. Treat the invite as a password. Anyone holding it can attempt to pair. Generating a new invite rotates pairId and pairSecret, invalidating the previous invite.

Android creates a random deviceId and random nonce, then sends:

    {"type":"device.connect","connectionId":"<Relay-generated>","hostId":"...","pairId":"...","deviceId":"...","nonce":"...","proof":"..."}

proof is base64url(HMAC-SHA256(key = decoded pairSecret, data = UTF8(
TTP1|device-connect|<hostId>|<pairId>|<deviceId>|<nonce>))).

Relay forwards the request to the matching Host socket without learning the pair secret. Host verifies pairId and proof. Host replies:

    {"type":"host.device.auth.result","protocol":1,"hostId":"...","connectionId":"<same Relay-generated id>","deviceId":"...","accepted":true,"nonce":"...","proof":"..."}

The response proof is base64url(HMAC-SHA256(key = decoded pairSecret, data = UTF8(
TTP1|host-accept|<hostId>|<pairId>|<deviceId>|<nonce>))).

Relay forwards the result to the waiting phone connection. Android verifies the response proof before treating the Host as authenticated. Relay must not synthesize an accepted result.

## End-to-end encrypted data envelope

Application content is never sent to Relay as plaintext JSON. Outer WebSocket messages carry only routing metadata plus an encrypted envelope:

    {"type":"device.request","hostId":"...","pairId":"...","deviceId":"...","envelope":{"v":1,"pairId":"...","deviceId":"...","iv":"...","data":"...","mac":"..."}}

Host response uses the same envelope structure:

    {"type":"host.data","hostId":"...","pairId":"...","deviceId":"...","envelope":{"v":1,"pairId":"...","deviceId":"...","iv":"...","data":"...","mac":"..."}}

Relay forwards the envelope byte-for-byte. It may inspect outer type, hostId, pairId, deviceId, message size and connection metadata, but it cannot decrypt application content.

### Key derivation and encryption (must match byte-for-byte)

1. Decode pairSecret from unpadded base64url; it is 32 random bytes.
2. salt = UTF8("TeamToPhone|E2E|v1|" + pairId + "|" + deviceId).
3. PRK = HMAC-SHA256(key=salt, data=pairSecret).
4. info = UTF8("AES-256-CBC+HMAC-SHA256").
5. T1 = HMAC-SHA256(key=PRK, data=info || 0x01).
6. T2 = HMAC-SHA256(key=PRK, data=T1 || info || 0x02).
7. AES key is T1; MAC key is T2.
8. Generate a fresh random 16-byte IV; encrypt UTF-8 JSON with AES-256-CBC and PKCS#7 padding.
9. ivText and dataText are unpadded base64url.
10. macInput = UTF8("TTP1\n" + pairId + "\n" + deviceId + "\n" + ivText + "\n" + dataText).
11. mac = base64url(HMAC-SHA256(key=MAC key, data=macInput)).
12. Envelope fields are v=1, pairId, deviceId, iv, data, mac.

Verify the MAC in constant time before decrypting. Reject an unexpected pair/device ID, invalid version, invalid padding or failed MAC. Use a fresh IV for every envelope. Keep a bounded per-device replay cache (Host currently remembers the latest 1024 envelope MACs).

## Encrypted request bodies

After a successful device authentication, Android sends encrypted inner JSON:

    {"type":"request","requestId":"<random unique id>","operation":"state.get"}

or:

    {"type":"request","requestId":"<random unique id>","operation":"messages.get","chatId":"<chat id>","before":"<optional message key>","limit":60}

Host sends encrypted inner JSON response:

    {"type":"response","requestId":"<same id>","ok":true,"payload":<existing Host API JSON object>}

or an encrypted error response. limit is clamped to 1..300. Host remains read-only and must never write to the Teams cache.

When a changed Teams snapshot is detected, Host sends an encrypted notification body:

    {"type":"snapshot.changed","updatedAt":<snapshot timestamp>}

Android then requests state.get and updates the visible list. It must not infer or invent messages from the notification.

## Limits, logging and failures

- Maximum outer WebSocket JSON message: 2 MiB.
- No tokens, pairing secrets, message HTML, attachment URLs, message JSON or encrypted payloads in logs.
- Log only event type, timestamp, status code/reason category and non-sensitive connection metadata.
- Use random request IDs and reject duplicates. Host currently caches 1024 recent request IDs and 1024 recent authenticated envelope MACs per device, and 512 recent authenticated connection nonces per device. Device reconnects must re-authenticate with a fresh random 128-bit-or-longer nonce and pairing proof.
- Relay should rate-limit unregistered sockets, invalid pair attempts and large messages.
- Host reconnect uses exponential backoff (2 seconds to 60 seconds).
- Revoking all paired access: generate a new pairing invite; the previous pairId/secret becomes invalid.
- Host/phone disconnect must clear the Relay's in-memory socket mapping.

## Current Host implementation status

The Windows Host implements outbound WSS, enrollment/resume, DPAPI-protected credentials, out-of-band pairing invite generation, device proof verification, AES-256-CBC + HMAC-SHA256 envelopes, request replay filtering, state/messages responses and encrypted snapshot-change notifications.

The Relay and Android implementations must follow this contract. Until both are deployed and end-to-end tests pass, keep the existing Host executable in use and do not route real company Teams messages through the VM.
