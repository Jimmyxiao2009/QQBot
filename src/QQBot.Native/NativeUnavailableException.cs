namespace QQBot.Native;

/// <summary>
/// The portable native library could not be found or loaded. No fallback
/// algorithm is substituted, so callers can report the problem explicitly.
/// </summary>
public sealed class NativeUnavailableException : DllNotFoundException
{
    public NativeUnavailableException(string message) : base(message) { }

    public NativeUnavailableException(string message, Exception innerException)
        : base(message, innerException) { }
}

/// <summary>
/// A native artifact exists but cannot be loaded or does not expose a compatible
/// ABI. This is a deployment/programming error, never an optional skip.
/// </summary>
public sealed class NativeArtifactInvalidException : InvalidOperationException
{
    public NativeArtifactInvalidException(string message) : base(message) { }

    public NativeArtifactInvalidException(string message, Exception innerException)
        : base(message, innerException) { }
}

/// <summary>The library loaded, but was built without the requested feature.</summary>
public sealed class NativeFeatureUnavailableException : NotSupportedException
{
    public NativeFeatureUnavailableException(string message) : base(message) { }
}
