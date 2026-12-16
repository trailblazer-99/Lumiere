using System.Runtime.InteropServices;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Exception-free detection of MSIX package identity so unpackaged launches never throw
/// first-chance WinRT exceptions probing <c>ApplicationData.Current</c> or <c>Package.Current</c>.
/// </summary>
internal static class PackageIdentityHelper
{
    private const int AppModelErrorNoPackage = 15700;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, char[]? packageFullName);

    /// <summary>
    /// Gets a value indicating whether the current process has an MSIX package identity.
    /// </summary>
    public static bool IsPackaged { get; } = DetectIsPackaged();

    private static bool DetectIsPackaged()
    {
        try
        {
            int length = 0;
            int result = GetCurrentPackageFullName(ref length, null);
            return result != AppModelErrorNoPackage;
        }
        catch
        {
            return false;
        }
    }
}
