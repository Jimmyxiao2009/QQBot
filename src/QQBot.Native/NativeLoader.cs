using System.Reflection;
using System.Runtime.InteropServices;
using RuntimeNativeLibrary = System.Runtime.InteropServices.NativeLibrary;

namespace QQBot.Native;

public static class NativeLoader
{
    internal const string LibraryEnvironmentVariable = "QQWP_NATIVE_LIBRARY";
    private static readonly Lazy<IntPtr> Handle = new(LoadCore, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly object ResolverGate = new();
    private static bool _resolverInstalled;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetAbiInfoDelegate(out NativeAbiInfo info);

    internal static void Initialize()
    {
        lock (ResolverGate)
        {
            if (_resolverInstalled)
                return;
            RuntimeNativeLibrary.SetDllImportResolver(typeof(NativeLoader).Assembly, ResolveDllImport);
            _resolverInstalled = true;
        }
    }

    private static IntPtr ResolveDllImport(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != NativeProbePlan.NativeFileName &&
            !libraryName.Equals("qqwp_native.dll", StringComparison.OrdinalIgnoreCase) &&
            !libraryName.Equals("libqqwp_native.dll", StringComparison.OrdinalIgnoreCase))
            return IntPtr.Zero;
        return EnsureLoaded();
    }

    /// <summary>Loads the native library or throws with every attempted location.</summary>
    public static IntPtr EnsureLoaded()
    {
        Initialize();
        return Handle.Value;
    }

    public static bool IsAvailable
    {
        get
        {
            try
            {
                _ = EnsureLoaded();
                return true;
            }
            catch (NativeUnavailableException)
            {
                return false;
            }
        }
    }

    /// <summary>Probe logic shared by the loader and tests; it never loads a library.</summary>
    internal static IEnumerable<string> CandidatePaths(
        IEnumerable<string> roots, OSPlatform platform, string architecture,
        string? runtimeId, string? explicitLibrary)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(explicitLibrary))
        {
            string explicitPath = Path.GetFullPath(explicitLibrary);
            if (seen.Add(explicitPath))
                yield return explicitPath;
        }

        runtimeId ??= RuntimeInformation.RuntimeIdentifier;
        var rids = new List<string>();
        if (!string.IsNullOrWhiteSpace(runtimeId))
            rids.Add(runtimeId);
        foreach (string fallback in NativeProbePlan.RuntimeIds(platform, architecture))
            if (!rids.Contains(fallback, StringComparer.OrdinalIgnoreCase))
                rids.Add(fallback);

        IEnumerable<string> probeRids = rids.Count > 0 ? rids : new List<string> { string.Empty };
        foreach (string root in roots.Distinct(StringComparer.Ordinal))
        {
            foreach (string fileName in NativeProbePlan.FileNames(platform))
            {
                foreach (string rid in probeRids)
                {
                    foreach (string relative in NativeProbePlan.RelativeProbePaths(fileName, rid))
                    {
                        string path = Path.GetFullPath(Path.Combine(root, relative));
                        if (seen.Add(path))
                            yield return path;
                    }
                }
            }
        }
    }

    private static IntPtr LoadCore()
    {
        string? explicitLibrary = Environment.GetEnvironmentVariable(LibraryEnvironmentVariable);
        string[] roots =
        [
            AppContext.BaseDirectory,
            Path.GetDirectoryName(typeof(NativeLoader).Assembly.Location) ?? AppContext.BaseDirectory,
            Directory.GetCurrentDirectory()
        ];
        var attempts = CandidatePaths(roots, GetPlatform(), RuntimeInformation.ProcessArchitecture.ToString(),
            RuntimeInformation.RuntimeIdentifier, explicitLibrary).ToArray();
        NativeArtifactInvalidException? invalidArtifact = null;
        foreach (string path in attempts)
        {
            if (!File.Exists(path))
                continue;
            try
            {
                if (RuntimeNativeLibrary.TryLoad(path, out IntPtr handle))
                {
                    ValidateAbi(handle, path);
                    return handle;
                }
                invalidArtifact ??= new NativeArtifactInvalidException(
                    $"Native artifact '{path}' exists but could not be loaded (wrong architecture, " +
                    "corrupt file, or missing dependent library).");
            }
            catch (NativeArtifactInvalidException ex)
            {
                invalidArtifact ??= ex;
            }
        }

        if (invalidArtifact is not null)
            throw invalidArtifact;
        throw new NativeUnavailableException(
            "The qqwp_native library was not found or could not be loaded. " +
            "Build it with CMake and copy it beside the application or into " +
            $"runtimes/<rid>/native. Set {LibraryEnvironmentVariable} to an explicit library path. " +
            "No managed fallback is used. Attempted: " + string.Join(", ", attempts));
    }

    private static void ValidateAbi(IntPtr handle, string path)
    {
        // Do not re-enter P/Invoke here: this method may itself be running from
        // the DllImportResolver. A function pointer validates the library before
        // any facade (including signer state calls) is allowed to use it.
        if (!RuntimeNativeLibrary.TryGetExport(handle, "qqwp_get_abi_info", out IntPtr export))
            throw new NativeArtifactInvalidException(
                $"Native library '{path}' is stale or incompatible: it has no qqwp_get_abi_info export.");
        var getInfo = Marshal.GetDelegateForFunctionPointer<GetAbiInfoDelegate>(export);
        if (getInfo(out NativeAbiInfo info) == 0)
            throw new NativeArtifactInvalidException($"Native library '{path}' failed its ABI probe.");
        // Feature/version mismatches intentionally remain hard failures rather
        // than being converted into an optional-library skip.
        info.EnsureCompatible();
    }

    private static OSPlatform GetPlatform()
    {
        if (OperatingSystem.IsWindows()) return OSPlatform.Windows;
        if (OperatingSystem.IsMacOS()) return OSPlatform.OSX;
        if (OperatingSystem.IsLinux()) return OSPlatform.Linux;
        throw new PlatformNotSupportedException("qqwp_native currently supports Windows, Linux and macOS.");
    }
}
