using System.Runtime.InteropServices;

namespace AetheriumForge.Core.Common;

/// <summary>
/// Creates NTFS hard links. .NET has no managed API for hard links, so this calls <c>CreateHardLinkW</c>.
/// </summary>
public static class HardLink
{
    /// <summary>Tries to create <paramref name="linkPath"/> as a hard link to <paramref name="existingPath"/>.</summary>
    /// <param name="linkPath">The new file; it must not exist.</param>
    /// <param name="existingPath">The existing file.</param>
    /// <returns>
    /// <see langword="true"/> when the link was created; <see langword="false"/> when the OS refused it, for example because the two paths
    /// are on different volumes or the file system has no hard links.
    /// </returns>
    public static bool TryCreate(string linkPath, string existingPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(linkPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(existingPath);

        return NativeMethods.CreateHardLinkW(Path.GetFullPath(linkPath), Path.GetFullPath(existingPath), IntPtr.Zero);
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
    }
}
