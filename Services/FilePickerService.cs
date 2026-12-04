using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using Windows.Storage.Pickers;

namespace LumiereMediaPlayer.Services;

/// <summary>
/// Production WinUI 3 implementation of <see cref="IFilePickerService"/>.
/// </summary>
public sealed class FilePickerService : IFilePickerService
{
    public async Task<IReadOnlyList<PickedMediaFile>> PickMultipleMediaFilesAsync(
        PickerLocationId startLocation,
        PickerViewMode viewMode,
        params string[] fileExtensions)
    {
        try
        {
            var picker = new FileOpenPicker
            {
                ViewMode = viewMode,
                SuggestedStartLocation = startLocation
            };
            FilePickerHelper.Initialize(picker);

            if (fileExtensions != null)
            {
                foreach (var ext in fileExtensions)
                {
                    if (!string.IsNullOrWhiteSpace(ext))
                    {
                        picker.FileTypeFilter.Add(ext);
                    }
                }
            }

            var files = await picker.PickMultipleFilesAsync();
            if (files == null || files.Count == 0)
            {
                return Array.Empty<PickedMediaFile>();
            }

            var results = new List<PickedMediaFile>(files.Count);
            foreach (var file in files)
            {
                try
                {
                    var props = await file.GetBasicPropertiesAsync();
                    results.Add(new PickedMediaFile(
                        file.Path,
                        file.DisplayName,
                        file.FileType,
                        (long)props.Size,
                        props.ItemDate));
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[FilePickerService] Error reading properties for {file?.Path}: {ex.Message}");
                }
            }
            return results;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[FilePickerService] PickMultipleMediaFilesAsync failed: {ex.Message}");
            return Array.Empty<PickedMediaFile>();
        }
    }

    public async Task<string?> PickSingleFolderPathAsync(PickerLocationId startLocation)
    {
        try
        {
            var picker = new FolderPicker
            {
                SuggestedStartLocation = startLocation
            };
            FilePickerHelper.Initialize(picker);
            picker.FileTypeFilter.Add("*");

            var folder = await picker.PickSingleFolderAsync();
            return folder?.Path;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[FilePickerService] PickSingleFolderPathAsync failed: {ex.Message}");
            return null;
        }
    }
}
