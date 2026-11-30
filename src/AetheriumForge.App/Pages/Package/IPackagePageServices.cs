using System.ComponentModel;

namespace AetheriumForge.App.Pages.Package;

/// <summary>
/// What the shell needs to know about the Package step: whether a build runs (Forge Start and closing the window ask first) and whether the
/// package is built (the rail's status).
/// </summary>
public interface IPackageBuildState : INotifyPropertyChanged
{
    /// <summary>Gets a value indicating whether a package build is running.</summary>
    bool IsBuilding { get; }

    /// <summary>Gets a value indicating whether the planned zip exists and is newer than the last finished texture.</summary>
    bool IsBuilt { get; }

    /// <summary>Asks before the app closes during a build; cancels the build (and waits for it to clean up) when the user agrees.</summary>
    /// <returns><see langword="true"/> when the app may close (no build, or the user chose to cancel it).</returns>
    Task<bool> ConfirmCloseAsync();
}

/// <summary>The desktop services of the Package page: Explorer and the close-during-build question.</summary>
public interface IPackagePageServices
{
    /// <summary>Opens a folder in Explorer.</summary>
    /// <param name="folder">The folder.</param>
    void OpenFolder(string folder);

    /// <summary>Opens Explorer with a file selected.</summary>
    /// <param name="file">The file.</param>
    void ShowInFolder(string file);

    /// <summary>Asks whether to cancel a running package build and close the app.</summary>
    /// <returns><see langword="true"/> to cancel the build and close; <see langword="false"/> (the default and the cancel answer) to keep building.</returns>
    Task<bool> ConfirmCloseDuringBuildAsync();
}
