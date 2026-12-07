using WindowsCompanion.Core.Abstractions;
using WindowsCompanion.Core.Models;

namespace WindowsCompanion.Core.App;

/// <summary>
/// Loads and saves the session, keeping non-secret configuration in settings.json
/// and the webhook credentials in the platform secret store.
/// </summary>
/// <remarks>
/// This exists so the split - and the migration off plaintext - is testable without
/// Windows. Getting the migration wrong would make an existing install look
/// unregistered, register a second time and leave a duplicate device in Home
/// Assistant, which is exactly the sort of failure that only shows up on upgrade.
/// </remarks>
public sealed class SessionStore
{
    public const string WebhookIdKey = "webhook_id";
    public const string CloudhookUrlKey = "cloudhook_url";

    private readonly SettingsStore _settings;
    private readonly ISecretStore _secrets;

    public SessionStore(SettingsStore settings, ISecretStore secrets)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
    }

    /// <summary>
    /// Loads the session, transparently migrating a webhook id left in plaintext by
    /// an older version.
    /// </summary>
    public ServerConfig? Load()
    {
        var config = _settings.Load();
        if (config is null) return null;

        config.WebhookId = _secrets.Get(WebhookIdKey);
        config.CloudhookUrl = _secrets.Get(CloudhookUrlKey);

        var migrated = false;

        if (string.IsNullOrEmpty(config.WebhookId) && !string.IsNullOrEmpty(config.LegacyWebhookId))
        {
            config.WebhookId = config.LegacyWebhookId;
            migrated = true;
        }

        if (string.IsNullOrEmpty(config.CloudhookUrl) && !string.IsNullOrEmpty(config.LegacyCloudhookUrl))
        {
            config.CloudhookUrl = config.LegacyCloudhookUrl;
            migrated = true;
        }

        // Brings a single-URL install onto the internal/external model without
        // changing the address it is already using.
        if (config.MigrateRoutes()) migrated = true;

        // Re-saving is what actually removes the plaintext copy from disk.
        if (migrated) Save(config);

        return config;
    }

    public void Save(ServerConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.RequireRegistrationCredentials();

        // Record the registration before its credential, so a failed credential
        // write leaves a session that fails closed instead of re-registering. The
        // marker goes onto the previously saved settings so that pending edits are
        // not committed before the credential writes succeed.
        if (config.Registered && !config.RegistrationEstablished)
        {
            var checkpoint = _settings.Load() ?? config;
            var checkpointWasEstablished = checkpoint.RegistrationEstablished;
            checkpoint.RegistrationEstablished = true;
            try
            {
                _settings.Save(checkpoint);
            }
            catch
            {
                checkpoint.RegistrationEstablished = checkpointWasEstablished;

                // Without the marker, the stored credential is the only proof of
                // a registration that already succeeded; keep it so a restart
                // reuses the device rather than registering it again.
                try
                {
                    StoreOrDelete(WebhookIdKey, config.WebhookId);
                    StoreOrDelete(CloudhookUrlKey, config.CloudhookUrl);
                }
                catch
                {
                    // Best effort: the settings failure is the error to report.
                }

                throw;
            }

            config.RegistrationEstablished = true;
        }

        StoreOrDelete(WebhookIdKey, config.WebhookId);
        StoreOrDelete(CloudhookUrlKey, config.CloudhookUrl);

        // Ensure a migrated install stops carrying the plaintext values.
        config.LegacyWebhookId = null;
        config.LegacyCloudhookUrl = null;

        _settings.Save(config);
    }

    /// <summary>Removes both the configuration and the webhook credentials.</summary>
    public void Delete()
    {
        _secrets.Delete(WebhookIdKey);
        _secrets.Delete(CloudhookUrlKey);
        _settings.Delete();
    }

    private void StoreOrDelete(string key, string? value)
    {
        var stored = _secrets.Get(key);
        if (string.Equals(stored, value, StringComparison.Ordinal)
            || (string.IsNullOrEmpty(stored) && string.IsNullOrEmpty(value)))
            return;

        if (string.IsNullOrEmpty(value)) _secrets.Delete(key);
        else _secrets.Save(key, value);
    }
}
