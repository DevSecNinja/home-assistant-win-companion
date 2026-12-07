# Phase 0 Research: Windows Companion for Home Assistant

## Decision: UI framework — WinUI 3 (Windows App SDK)

**Rationale**: User requested "Windows native UIs". WinUI 3 is Microsoft's current
native, Fluent-design UI stack, supports Mica material, system theming, and
packaged/unpackaged deployment. The companion is lean and tray-resident, so it does
not embed a browser; Home Assistant itself opens in the user's default browser.

**Alternatives considered**: WPF (mature but older visuals), .NET MAUI (cross-platform
overhead not needed for a Windows-only app). Rejected to keep the experience natively
Windows and modern.

## Decision: Authentication — OAuth2 (IndieAuth) loopback

**Rationale**: To avoid asking users to create and paste a long-lived token, the
companion uses Home Assistant''s OAuth2 IndieAuth flow with a **loopback redirect**.
The app opens `/auth/authorize` in the default browser with
`client_id == redirect_uri == http://localhost:<fixed-port>/`; HA accepts this
because the two share an origin (verified against home-assistant/core
`indieauth.verify_redirect_uri`, which allows loopback hosts and same scheme+netloc
without fetching the client_id page). A local `TcpListener` captures the returned
`code`, which is exchanged at `/auth/token` for an access + refresh token. Access
tokens (~30 min) are refreshed on demand; the refresh token is stored in the
Credential Locker.

**Fixed port requirement**: HA''s `/auth/token` refresh grant checks
`refresh_token.client_id == client_id` (home-assistant/core auth token endpoint,
`_async_handle_refresh_token`). Because `client_id` equals the loopback redirect
URL, the port must be **fixed** across restarts, or refresh would fail. We use a
fixed dedicated port.

**Alternatives considered**: User-pasted long-lived token (worse UX, more error-prone,
rejected); ephemeral loopback port (breaks refresh due to client_id validation,
rejected).

## Decision: Home Assistant access — open in default browser (no embedded web view)

**Rationale**: A lean companion keeps the app small and avoids shipping/securing a
Chromium runtime. Instead of embedding the HA frontend, the companion exposes an
"Open Home Assistant" action (window button + tray menu) that launches the configured
base URL in the user''s default browser via `Process.Start` with `UseShellExecute`.
The browser already holds the user''s HA web session, so no token injection is needed.

## Decision: Device registration — `/api/mobile_app/registrations`

**Rationale**: Documented native app integration. POST with device/app metadata and
`supports_encryption=false` returns `{ webhook_id, secret?, cloudhook_url?,
remote_ui_url? }`. `webhook_id` is then used for all sensor traffic. We persist a
stable `device_id` (GUID) and the returned `webhook_id`.

**Key fields we send**: `device_id`, `app_id=io.homeassistant.windows`,
`app_name="Windows Companion for Home Assistant"`, `app_version`, `device_name`
(machine name), `manufacturer`, `model`, `os_name="Windows"`, `os_version`,
`supports_encryption=false`.

### Registration credential lifecycle hardening (2026-12-07)

Full mobile-app registration can reattach the tracker to the registering user's
person, even when the stable device id is reused. Updating existing registration
metadata is not the same operation. This protocol behavior was established in the
preceding investigation; the credential-loss trigger in the reported incident
remains unproven.

Code inspection identified two avoidable risks: every session save rewrote webhook
credentials through a delete-before-add sequence, and all Credential Locker read
exceptions were converted into absence. An interrupted/failed rewrite could lose
the existing credential; an access error could make it appear lost. Neither risk
is evidence that it occurred in this incident.

Session saves now compare stored values before writing. Windows writes no longer
delete a working entry before adding its replacement. Only `ERROR_NOT_FOUND`
(`0x80070490`) from credential lookup is treated as absence; password retrieval and
other access failures propagate. Legacy-resource migration retains its existing
best-effort, copy-before-remove behavior.

A non-secret `RegistrationEstablished` flag is saved before credentials are stored,
so a failed credential write after a successful registration fails closed on the
next start. The flag is written onto the previously saved settings (or onto the new
session if none exist), so pending preference edits are committed only after the
credential writes succeed; a failed flag write leaves the in-memory flag unset so a
retry writes it first. The credentials are still stored, best effort, when that flag
write fails, so a restart reuses the registration instead of registering again.
Earlier releases' instance device id or registered-sensor records also provide
registration evidence. Missing credentials in these sessions block full
registration and settings saves rather than silently relinking the tracker or
erasing credentials. This does not recover genuinely lost secrets or prevent an
explicit remove-server followed by new registration from relinking a tracker.
Startup errors are displayed using the existing connection-error UI, which also
offers the confirmed remove-server action when a saved session exists; removal
revokes the refresh token using the saved non-secret URL. Failed update-mode,
idle-threshold, window-title and connection-settings saves restore the previous
value instead of crashing or leaving it active; the window-title error is shown
beside its control in Sensors.
Pre-window
update preferences and hidden-start eligibility read only non-secret configuration;
credential validation is deferred until the connection-error UI exists. Sign-in
checks the saved session before opening the browser, and revokes a newly issued
refresh token if the check fails after OAuth. If the new session cannot be saved,
the previous refresh token is restored and the new one is revoked. The new token
is kept only when the previous one cannot be put back, because it is then the
only stored credential.

When Home Assistant rejects the refresh token (AuthError) or only the refresh
token is missing while the registration credentials are intact, the Connect panel
shows an informational "Sign in again" notice with the saved URL prefilled. Signing
in again keeps the existing webhook and only updates registration metadata, so the
tracker is not re-attached. The credential-lost error explains that removing the
saved server and signing in registers a new device and re-attaches its tracker.

Windows API reference:
[PasswordVault.Retrieve](https://learn.microsoft.com/uwp/api/windows.security.credentials.passwordvault.retrieve)
documents that an absent match throws. No live Credential Locker or Home Assistant
access is required by the focused Core regression tests.

## Decision: Sensors — webhook `register_sensor` / `update_sensor`

**Rationale**: Documented. Register once per unique_id, then send periodic
`update_sensor` batches. Initial sensors:

- `battery_level` — `type=sensor`, `device_class=battery`, `unit=%`,
  `state_class=measurement`, value 0–100.
- `battery_state` — `type=sensor`, `device_class=enum`, values like
  `charging`/`discharging`/`full`/`not_charging`/`plugged in`.

Battery data comes from Win32 `GetSystemPowerStatus` (P/Invoke), which returns AC
line status, battery flag, and battery life percent, and works for laptops; desktops
without a battery report "no system battery" → handled gracefully.

## Decision: Notifications — mobile_app local push channel → Windows toast

**Rationale**: Windows has no push channel equivalent to APNS/FCM used by the mobile
apps. Home Assistant's `mobile_app` integration supports a **local push channel**
over the app's own authenticated WebSocket, which fits Windows exactly: no cloud
service and no inbound HTTP listener needed.

The registration declares `app_data.push_websocket_channel = true`; this is what
makes HA's `supports_push()` return true and therefore what exposes the PC as a
notify target (`notify.mobile_app_<device_name>` plus a notify entity). The app then
sends `mobile_app/push_notification_channel` after `auth_ok` and renders each pushed
notification as a native toast via the Windows App SDK `AppNotification` API. We
request `support_confirm` and reply with `mobile_app/push_notification_confirm`,
because HA tears the channel down if a notification is not acknowledged within 10s.

**Rejected**: `subscribe_events` with `event_type=persistent_notification`. Home
Assistant never fires such a bus event — `persistent_notification` uses an internal
dispatcher signal (`persistent_notifications_updated`) — so this silently never
fires. The supported equivalent is the `persistent_notification/subscribe`
WebSocket command, which mirrors the notification drawer rather than delivering
targeted notifications, so it does not serve US3.

**Alternatives considered**: cloud push via `push_token`/`push_url` (needs HA's
push proxy and an inbound URL; out of scope), or polling REST (higher latency,
chattier).

## Decision: Secret storage — Windows Credential Locker (PasswordVault)

**Rationale**: `Windows.Security.Credentials.PasswordVault` provides per-user
encrypted storage without extra dependencies. Wrapped behind `ISecretStore` so tests
use an in-memory fake and the constitution's no-plaintext rule is enforced.

## Decision: Tray icon — H.NotifyIcon.WinUI

**Rationale**: WinUI 3 has no built-in `NotifyIcon`. `H.NotifyIcon.WinUI` is the
widely used, maintained library for a system tray icon and context menu in WinUI 3,
enabling run-in-background with show/hide/exit and status.

## Resilience notes

- Reconnect uses exponential backoff (1s, 2s, 4s … capped at 60s) with 0-20%
  positive jitter. It resets only after 30 authenticated seconds; early clean
  closes continue the progression.
- Windows offline state uses a five-minute wait. A user retry or meaningful
  network-profile change bypasses one wait, with duplicate signals coalesced.
- Failed periodic sensor pushes back off to a 15-minute cap, and noisy sensor
  changes do not queue pushes while reporting is already failing.
- Subscribe to `SystemEvents.PowerModeChanged` / session resume to trigger immediate
  reconnect and a sensor refresh.
- Auth failures (401/invalid token) transition to an `AuthError` state that stops the
  retry loop and prompts re-authentication rather than hammering the server.

## Open items deferred from the initial release

- Encrypted webhook payloads (`supports_encryption=true`).
- Zeroconf discovery of the HA instance.
- Additional sensors (network, active/idle, camera/mic in-use, location).
