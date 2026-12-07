using System.Text.Json;
using WindowsCompanion.Core.Abstractions;
using WindowsCompanion.Core.App;
using WindowsCompanion.Core.Models;
using Xunit;

namespace WindowsCompanion.Core.Tests;

public class SessionStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"ha-session-{Guid.NewGuid():N}.json");

    private sealed class FakeSecrets : ISecretStore
    {
        public readonly Dictionary<string, string> Values = new(StringComparer.Ordinal);
        public readonly List<string> Writes = [];
        public Exception? ReadFailure;
        public Exception? WriteFailure;

        public void Save(string key, string value)
        {
            if (WriteFailure is not null) throw WriteFailure;
            Writes.Add(key);
            Values[key] = value;
        }

        public string? Get(string key)
        {
            if (ReadFailure is not null) throw ReadFailure;
            return Values.TryGetValue(key, out var v) ? v : null;
        }

        public void Delete(string key)
        {
            Writes.Add(key);
            Values.Remove(key);
        }
    }

    private (SessionStore Store, FakeSecrets Secrets, SettingsStore Settings) Create()
    {
        var settings = new SettingsStore(_path);
        var secrets = new FakeSecrets();
        return (new SessionStore(settings, secrets), secrets, settings);
    }

    [Fact]
    public void Webhook_credentials_go_to_the_secret_store_not_the_file()
    {
        var (store, secrets, _) = Create();

        store.Save(new ServerConfig
        {
            BaseUrl = "https://ha.local:8123/",
            DeviceId = "dev-1",
            WebhookId = "super-secret-webhook",
            CloudhookUrl = "https://hooks.nabu.casa/super-secret-webhook"
        });

        var json = File.ReadAllText(_path);

        // Anyone who can read the webhook id can post sensor data and receive this
        // user's notifications, so it must never reach disk in the clear.
        Assert.DoesNotContain("super-secret-webhook", json);
        Assert.Equal("super-secret-webhook", secrets.Values[SessionStore.WebhookIdKey]);
        Assert.Equal("https://hooks.nabu.casa/super-secret-webhook", secrets.Values[SessionStore.CloudhookUrlKey]);
    }

    [Fact]
    public void Round_trip_restores_the_webhook_id()
    {
        var (store, secrets, _) = Create();
        store.Save(new ServerConfig { BaseUrl = "https://ha.local:8123/", DeviceId = "dev-1", WebhookId = "wh-1" });

        var reloaded = new SessionStore(new SettingsStore(_path), secrets).Load();

        Assert.NotNull(reloaded);
        Assert.Equal("wh-1", reloaded!.WebhookId);
        Assert.True(reloaded.Registered);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Legacy_plaintext_webhook_id_is_migrated_and_erased(bool registrationEstablished)
    {
        // A settings.json written by a version that stored the webhook id in the clear.
        File.WriteAllText(_path, $$"""
            {
              "BaseUrl": "https://ha.local:8123/",
              "DeviceId": "dev-1",
              "RegistrationEstablished": {{(registrationEstablished ? "true" : "false")}},
              "WebhookId": "legacy-webhook",
              "CloudhookUrl": "https://hooks.nabu.casa/legacy-webhook",
              "RemoteUiUrl": null
            }
            """);

        var (store, secrets, _) = Create();
        var config = store.Load();

        // Without migration the install would look unregistered, register again and
        // leave a duplicate device in Home Assistant.
        Assert.NotNull(config);
        Assert.Equal("legacy-webhook", config!.WebhookId);
        Assert.True(config.Registered);
        Assert.True(config.RegistrationEstablished);

        Assert.Equal("legacy-webhook", secrets.Values[SessionStore.WebhookIdKey]);
        Assert.Equal("https://hooks.nabu.casa/legacy-webhook", secrets.Values[SessionStore.CloudhookUrlKey]);

        // Loading must also remove the plaintext copy from disk.
        Assert.DoesNotContain("legacy-webhook", File.ReadAllText(_path));
    }

    [Fact]
    public void The_secret_store_wins_over_a_stale_plaintext_value()
    {
        File.WriteAllText(_path, """
            { "BaseUrl": "https://ha.local:8123/", "DeviceId": "dev-1", "WebhookId": "stale" }
            """);

        var (store, secrets, _) = Create();
        secrets.Values[SessionStore.WebhookIdKey] = "current";

        Assert.Equal("current", store.Load()!.WebhookId);
    }

    [Fact]
    public void Delete_removes_the_file_and_the_secrets()
    {
        var (store, secrets, _) = Create();
        store.Save(new ServerConfig { BaseUrl = "https://ha.local:8123/", DeviceId = "d", WebhookId = "wh" });

        store.Delete();

        Assert.False(File.Exists(_path));
        Assert.Empty(secrets.Values);
    }

    [Fact]
    public void Sensor_preferences_still_persist_in_the_file()
    {
        var (store, _, _) = Create();
        var config = new ServerConfig { BaseUrl = "https://ha.local:8123/", DeviceId = "d", WebhookId = "wh" };
        config.Sensors.Set("ip_address", true);
        config.Sensors.IdleThresholdSeconds = 900;

        store.Save(config);
        var reloaded = store.Load();

        Assert.True(reloaded!.Sensors.Enabled["ip_address"]);
        Assert.Equal(900, reloaded.Sensors.IdleThresholdSeconds);
    }

    [Fact]
    public void Legacy_property_is_not_written_back_out()
    {
        var (store, _, _) = Create();
        store.Save(new ServerConfig { BaseUrl = "https://ha.local:8123/", DeviceId = "d", WebhookId = "wh" });

        using var document = JsonDocument.Parse(File.ReadAllText(_path));
        Assert.False(document.RootElement.TryGetProperty("WebhookId", out _));
        Assert.False(document.RootElement.TryGetProperty("CloudhookUrl", out _));
    }

    [Fact]
    public void An_install_from_the_single_url_era_stays_in_default_mode()
    {
        File.WriteAllText(_path, """
            { "BaseUrl": "https://ha.example.com/", "DeviceId": "dev-1" }
            """);

        var (store, _, _) = Create();
        var config = store.Load();

        Assert.NotNull(config);
        Assert.False(config!.RouteAssignmentPending);
        Assert.False(config.UseSeparateUrls);
        Assert.Equal("https://ha.example.com/", config.BaseUrl);
        Assert.Null(config.InternalUrl);
        Assert.Null(config.ExternalUrl);
        Assert.Equal(ConnectionMode.Automatic, config.ConnectionMode);
        Assert.Empty(config.TrustedNetworks.Cidrs);

        Assert.DoesNotContain("\"UseSeparateUrls\":true", File.ReadAllText(_path));
    }

    [Fact]
    public void Adding_cidr_support_preserves_an_existing_registered_routing_session()
    {
        File.WriteAllText(_path, """
            {
              "BaseUrl": "https://ha.example.com/",
              "DeviceId": "dev-1",
              "InternalUrl": "https://ha.lan.example/",
              "ExternalUrl": "https://ha.example.com/",
              "UseSeparateUrls": true,
              "TrustedNetworks": {
                "Ssids": [ "HomeNet" ],
                "TrustWiredNetworks": false
              }
            }
            """);
        var (store, secrets, _) = Create();
        secrets.Values[SessionStore.WebhookIdKey] = "existing-webhook";

        var config = store.Load()!;

        Assert.True(config.Registered);
        Assert.Equal("existing-webhook", config.WebhookId);
        Assert.True(config.UseSeparateUrls);
        Assert.Equal(["HomeNet"], config.TrustedNetworks.Ssids);
        Assert.Empty(config.TrustedNetworks.Cidrs);
    }

    [Fact]
    public void An_install_that_already_has_routes_is_loaded_unchanged()
    {
        var (store, _, _) = Create();
        var config = new ServerConfig
        {
            BaseUrl = "http://ha.local:8123/",
            DeviceId = "dev-1",
            WebhookId = "wh",
            InternalUrl = "http://ha.local:8123/",
            ExternalUrl = "https://ha.example.com/",
            UseSeparateUrls = true,
            ConnectionMode = ConnectionMode.PreferInternal,
            InstanceDeviceId = "hass-dev-9"
        };
        config.TrustedNetworks.Ssids.Add("HomeNet");
        store.Save(config);

        var reloaded = store.Load()!;

        Assert.False(reloaded.RouteAssignmentPending);
        Assert.True(reloaded.UseSeparateUrls);
        Assert.Equal(ConnectionMode.PreferInternal, reloaded.ConnectionMode);
        Assert.Equal("hass-dev-9", reloaded.InstanceDeviceId);
        Assert.Equal(["HomeNet"], reloaded.TrustedNetworks.Ssids);
    }

    [Fact]
    public void Repeated_metadata_saves_do_not_rewrite_credentials()
    {
        var (store, secrets, _) = Create();
        var config = new ServerConfig
        {
            BaseUrl = "https://ha.example/",
            DeviceId = "dev-1",
            WebhookId = "test-webhook",
            CloudhookUrl = "https://hooks.example/test-webhook"
        };
        store.Save(config);
        secrets.Writes.Clear();

        for (var i = 0; i < 3; i++)
        {
            config = store.Load()!;
            config.Sensors.IdleThresholdSeconds = 600 + i;
            store.Save(config);
        }

        Assert.Empty(secrets.Writes);
        Assert.Equal("test-webhook", secrets.Values[SessionStore.WebhookIdKey]);
        Assert.Equal(602, store.Load()!.Sensors.IdleThresholdSeconds);
    }

    [Fact]
    public void Changed_credentials_are_stored_and_removed_optional_credentials_are_deleted()
    {
        var (store, secrets, _) = Create();
        var config = new ServerConfig
        {
            BaseUrl = "https://ha.example/",
            WebhookId = "old-webhook",
            CloudhookUrl = "https://hooks.example/old-webhook"
        };
        store.Save(config);
        secrets.Writes.Clear();

        config.WebhookId = "new-webhook";
        config.CloudhookUrl = null;
        store.Save(config);

        Assert.Equal([SessionStore.WebhookIdKey, SessionStore.CloudhookUrlKey], secrets.Writes);
        Assert.Equal("new-webhook", store.Load()!.WebhookId);
        Assert.Null(store.Load()!.CloudhookUrl);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Credential_access_failures_propagate_without_mutating_saved_state(bool saving)
    {
        var (store, secrets, _) = Create();
        var config = new ServerConfig { BaseUrl = "https://ha.example/", WebhookId = "test-webhook" };
        store.Save(config);
        var original = File.ReadAllText(_path);
        secrets.Writes.Clear();
        var failure = new UnauthorizedAccessException("Test credential access failure.");
        secrets.ReadFailure = failure;
        config.Sensors.IdleThresholdSeconds = 999;

        var actual = Assert.Throws<UnauthorizedAccessException>(() =>
        {
            if (saving) store.Save(config);
            else store.Load();
        });

        Assert.Same(failure, actual);
        Assert.Equal(original, File.ReadAllText(_path));
        Assert.Empty(secrets.Writes);
        Assert.Equal("test-webhook", secrets.Values[SessionStore.WebhookIdKey]);
    }

    [Theory]
    [InlineData("marker")]
    [InlineData("instance")]
    [InlineData("sensors")]
    public void Missing_credentials_of_a_known_registration_block_re_registration_and_saves(string evidence)
    {
        var (store, secrets, settings) = Create();
        var config = new ServerConfig { BaseUrl = "https://ha.example/", DeviceId = "dev-1" };
        if (evidence == "marker") config.RegistrationEstablished = true;
        if (evidence == "instance") config.InstanceDeviceId = "ha-device-1";
        if (evidence == "sensors") config.RegisteredSensors["battery"] = new RegisteredSensor();
        settings.Save(config);
        secrets.Values[SessionStore.CloudhookUrlKey] = "https://hooks.example/test-webhook";
        var original = File.ReadAllText(_path);

        var loaded = store.Load()!;
        var error = Assert.Throws<InvalidOperationException>(loaded.RequireRegistrationCredentials);
        Assert.Contains("Automatic device re-registration was blocked", error.Message);
        Assert.Throws<InvalidOperationException>(() => store.Save(loaded));

        Assert.Equal(original, File.ReadAllText(_path));
        Assert.Empty(secrets.Writes);
        Assert.Equal("https://hooks.example/test-webhook", secrets.Values[SessionStore.CloudhookUrlKey]);
    }

    [Fact]
    public void Successful_registration_persists_evidence_before_any_sensors_are_registered()
    {
        var (store, secrets, _) = Create();
        store.Save(new ServerConfig { BaseUrl = "https://ha.example/", WebhookId = "test-webhook" });
        secrets.Values.Clear();

        var loaded = store.Load()!;

        Assert.True(loaded.RegistrationEstablished);
        Assert.Empty(loaded.RegisteredSensors);
        Assert.Null(loaded.InstanceDeviceId);
        Assert.Throws<InvalidOperationException>(loaded.RequireRegistrationCredentials);
    }

    [Fact]
    public void A_new_session_can_register_and_an_existing_credential_can_resume()
    {
        var (store, _, _) = Create();
        var config = new ServerConfig { BaseUrl = "https://ha.example/", DeviceId = "dev-1" };
        store.Save(config);
        var loaded = store.Load()!;
        loaded.RequireRegistrationCredentials();
        Assert.False(loaded.Registered);
        Assert.False(loaded.RegistrationEstablished);

        loaded.WebhookId = "test-webhook";
        store.Save(loaded);
        loaded = store.Load()!;
        loaded.RequireRegistrationCredentials();
        Assert.True(loaded.Registered);

        store.Delete();
        var fresh = new ServerConfig { BaseUrl = "https://ha.example/" };
        store.Save(fresh);
        store.Load()!.RequireRegistrationCredentials();
        Assert.False(fresh.RegistrationEstablished);
    }

    [Fact]
    public void A_failed_credential_write_after_registration_fails_closed_on_restart()
    {
        var (store, secrets, _) = Create();
        var config = new ServerConfig { BaseUrl = "https://ha.example/", DeviceId = "dev-1" };
        store.Save(config);
        secrets.WriteFailure = new IOException("Test credential write failure.");
        config.WebhookId = "test-webhook";

        Assert.Throws<IOException>(() => store.Save(config));
        Assert.Empty(secrets.Values);

        var restarted = Create().Store.Load()!;
        Assert.False(restarted.Registered);
        Assert.True(restarted.RegistrationEstablished);
        var error = Assert.Throws<InvalidOperationException>(restarted.RequireRegistrationCredentials);
        Assert.Contains("Automatic device re-registration was blocked", error.Message);
    }

    [Fact]
    public void A_markerless_upgrade_checkpoint_does_not_commit_pending_edits_before_credentials()
    {
        var (store, secrets, settings) = Create();
        settings.Save(new ServerConfig { BaseUrl = "https://ha.example/", DeviceId = "dev-1" });
        secrets.Values[SessionStore.WebhookIdKey] = "test-webhook";
        var config = settings.Load()!;
        config.WebhookId = "test-webhook";
        var savedThreshold = config.Sensors.IdleThresholdSeconds;
        config.Sensors.IdleThresholdSeconds = savedThreshold + 60;
        secrets.ReadFailure = new UnauthorizedAccessException("Test credential access failure.");

        Assert.Throws<UnauthorizedAccessException>(() => store.Save(config));

        var onDisk = settings.Load()!;
        Assert.True(onDisk.RegistrationEstablished);
        Assert.Equal(savedThreshold, onDisk.Sensors.IdleThresholdSeconds);
        Assert.Equal("test-webhook", secrets.Values[SessionStore.WebhookIdKey]);
    }

    [Fact]
    public void A_failed_registration_marker_write_keeps_the_credential_and_can_be_retried()
    {
        var (store, secrets, _) = Create();
        Directory.CreateDirectory(_path);
        try
        {
            var config = new ServerConfig { BaseUrl = "https://ha.example/", WebhookId = "test-webhook" };

            Assert.ThrowsAny<SystemException>(() => store.Save(config));
            Assert.False(config.RegistrationEstablished);
            Assert.Equal("test-webhook", secrets.Values[SessionStore.WebhookIdKey]);

            Directory.Delete(_path);
            store.Save(config);
            Assert.True(store.Load()!.RegistrationEstablished);
        }
        finally
        {
            if (Directory.Exists(_path)) Directory.Delete(_path);
        }
    }

    [Fact]
    public void A_registration_whose_settings_cannot_be_written_is_reused_after_restart()
    {
        var (store, secrets, settings) = Create();
        store.Save(new ServerConfig { BaseUrl = "https://ha.example/", DeviceId = "dev-1" });
        var config = settings.Load()!;
        config.WebhookId = "test-webhook";
        File.SetAttributes(_path, FileAttributes.ReadOnly);
        try
        {
            Assert.ThrowsAny<SystemException>(() => store.Save(config));
        }
        finally
        {
            File.SetAttributes(_path, FileAttributes.Normal);
        }

        var restarted = new SessionStore(new SettingsStore(_path), secrets).Load()!;
        Assert.True(restarted.Registered);
        Assert.Equal("test-webhook", restarted.WebhookId);
    }

    public void Dispose()
    {
        if (File.Exists(_path)) File.Delete(_path);
    }
}
