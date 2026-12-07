namespace WindowsCompanion.Core.Abstractions;

/// <summary>
/// Secure, platform-specific storage for secrets (tokens, webhook secrets).
/// Implementations MUST NOT persist values in plaintext.
/// </summary>
public interface ISecretStore
{
    void Save(string key, string value);
    /// <summary>Returns null only when absent; storage access failures must propagate.</summary>
    string? Get(string key);
    void Delete(string key);
}
