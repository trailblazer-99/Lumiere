using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Storage.Pickers;

namespace LumiereMediaPlayer.Services;

/// <summary>
/// Platform-neutral metadata descriptor for a user-picked media file.
/// </summary>
public sealed record PickedMediaFile(
    string Path,
    string DisplayName,
    string FileType,
    long SizeBytes,
    DateTimeOffset DateCreated);

/// <summary>
/// Wraps WinUI 3 file and folder pickers behind an injectable DI interface.
/// </summary>
public interface IFilePickerService
{
    Task<IReadOnlyList<PickedMediaFile>> PickMultipleMediaFilesAsync(
        PickerLocationId startLocation,
        PickerViewMode viewMode,
        params string[] fileExtensions);

    Task<string?> PickSingleFolderPathAsync(PickerLocationId startLocation);
}
