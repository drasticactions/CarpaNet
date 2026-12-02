namespace CarpaNet.Spaces;

/// <summary>
/// Base class of the protocol errors this package throws. Each carries a stable <see cref="Code"/>.
/// </summary>
public abstract class SpaceException : Exception
{
    /// <summary>
    /// Creates the exception.
    /// </summary>
    protected SpaceException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    /// <summary>
    /// Gets the error code.
    /// </summary>
    public abstract string Code { get; }
}

/// <summary>
/// A space token (delegation token, credential or client attestation) is malformed or invalid.
/// </summary>
public sealed class SpaceTokenException : SpaceException
{
    private readonly string _code;

    /// <summary>
    /// Creates the exception.
    /// </summary>
    public SpaceTokenException(string message, string code = "BadJwt", Exception? innerException = null)
        : base(message, innerException)
    {
        _code = code;
    }

    /// <inheritdoc/>
    public override string Code => _code;
}

/// <summary>
/// An HTTP message signature is missing or invalid.
/// </summary>
public sealed class SpaceSignatureException : SpaceException
{
    /// <summary>
    /// Creates the exception.
    /// </summary>
    public SpaceSignatureException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    /// <inheritdoc/>
    public override string Code => "BadSpaceSignature";
}

/// <summary>
/// A response MAC is missing or does not match.
/// </summary>
public sealed class SpaceMacException : SpaceException
{
    /// <summary>
    /// Creates the exception.
    /// </summary>
    public SpaceMacException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    /// <inheritdoc/>
    public override string Code => "InvalidSpaceMac";
}

/// <summary>
/// A KEM key is missing or is not a P-256 <c>did:key</c>.
/// </summary>
public sealed class SpaceKemException : SpaceException
{
    /// <summary>
    /// Creates the exception.
    /// </summary>
    public SpaceKemException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    /// <inheritdoc/>
    public override string Code => "InvalidKemKey";
}

/// <summary>
/// A record, commit, repo or blob failed verification.
/// </summary>
public sealed class SpaceRepoVerificationException : SpaceException
{
    /// <summary>
    /// Creates the exception.
    /// </summary>
    public SpaceRepoVerificationException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    /// <inheritdoc/>
    public override string Code => "InvalidSpaceRepo";
}

/// <summary>
/// A STAR archive is malformed.
/// </summary>
public sealed class StarFormatException : Exception
{
    /// <summary>
    /// Creates the exception.
    /// </summary>
    public StarFormatException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// A repo cannot be synced incrementally from a known state. Recover by syncing it in full.
/// </summary>
public sealed class RepoGapException : Exception
{
    /// <summary>
    /// Creates the exception.
    /// </summary>
    public RepoGapException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// A space is not governed by one of the expected policies.
/// </summary>
public sealed class UnsupportedSpacePolicyException : Exception
{
    /// <summary>
    /// Creates the exception.
    /// </summary>
    public UnsupportedSpacePolicyException(string? policyType)
        : base($"Unsupported space policy: {policyType}")
    {
        PolicyType = policyType;
    }

    /// <summary>
    /// Gets the <c>$type</c> of the unsupported policy.
    /// </summary>
    public string? PolicyType { get; }
}
