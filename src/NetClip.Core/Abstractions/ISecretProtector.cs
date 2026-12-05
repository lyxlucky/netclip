namespace NetClip.Core.Abstractions;

/// <summary>
/// Protects sensitive persisted secrets (such as LAN sync pre-shared keys) at rest.
/// Implementations should transparently read legacy plaintext values on <see cref="Unprotect"/>.
/// </summary>
public interface ISecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string storedValue);
}

public sealed class NullSecretProtector : ISecretProtector
{
    public static NullSecretProtector Instance { get; } = new();

    public string Protect(string plaintext) => plaintext ?? string.Empty;

    public string Unprotect(string storedValue) => storedValue ?? string.Empty;
}
