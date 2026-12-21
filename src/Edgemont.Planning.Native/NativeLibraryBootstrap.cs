using System.Reflection;
using System.Runtime.InteropServices;

namespace Edgemont.Planning.Native;

/// <summary>
/// Registers a deterministic cross-platform <see cref="DllImportResolver"/>
/// so <c>gravity_planner</c> and <c>wheel_math</c> shared libraries resolve reliably in development,
/// test runs, and published deployments across macOS, Linux, and Windows.
/// </summary>
internal static class NativeLibraryBootstrap
{
    private static int _initialized;

    internal static void EnsureRegistered()
    {
        if (Interlocked.Exchange(ref _initialized, 1) == 0)
        {
            NativeLibrary.SetDllImportResolver(typeof(NativeLibraryBootstrap).Assembly, ResolveLibrary);
        }
    }

    private static nint ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        // Try default probing first (handles published apps where native libs sit beside the binary).
        if (NativeLibrary.TryLoad(libraryName, assembly, searchPath, out nint handle))
        {
            return handle;
        }

        string fileName = GetPlatformLibraryFileName(libraryName);
        if (string.IsNullOrEmpty(fileName))
        {
            return nint.Zero;
        }

        // Probe repo-relative CMake build directories walking up from AppContext.BaseDirectory.
        string[] relativeSubDirs = libraryName switch
        {
            "gravity_planner" =>
            [
                Path.Combine("native", "engine", "build", "release"),
                Path.Combine("native", "engine", "build", "dev-debug"),
                Path.Combine("native", "engine", "build", "dev-san"),
            ],
            "wheel_math" =>
            [
                Path.Combine("native", "wheel_math", "build", "release"),
                Path.Combine("native", "wheel_math", "build", "debug"),
                Path.Combine("native", "wheel_math", "build", "asan-ubsan"),
            ],
            _ => [],
        };

        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        for (int depth = 0; depth < 8 && dir is not null; depth++, dir = dir.Parent)
        {
            foreach (string subDir in relativeSubDirs)
            {
                string candidate = Path.Combine(dir.FullName, subDir, fileName);
                if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out handle))
                {
                    return handle;
                }
            }
        }

        return nint.Zero;
    }

    private static string GetPlatformLibraryFileName(string libraryName)
    {
        if (OperatingSystem.IsMacOS())
        {
            return $"lib{libraryName}.dylib";
        }

        if (OperatingSystem.IsLinux())
        {
            return $"lib{libraryName}.so";
        }

        if (OperatingSystem.IsWindows())
        {
            return $"{libraryName}.dll";
        }

        return string.Empty;
    }
}
