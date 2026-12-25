using LumiereMediaPlayer.Helpers;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LumiereMediaPlayer.Services;

/// <summary>
/// Thread-safe WinUI 3 dialog service that enforces concurrency serialization and XamlRoot safeguards.
/// </summary>
public sealed class DialogService : IDialogService
{
    private readonly SemaphoreSlim _dialogLock = new(1, 1);
    private XamlRoot? _defaultXamlRoot;

    public void Initialize(XamlRoot? defaultXamlRoot)
    {
        _defaultXamlRoot = defaultXamlRoot;
    }

    public async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog, XamlRoot? xamlRoot = null)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        var targetRoot = xamlRoot ?? _defaultXamlRoot;
        if (targetRoot == null)
        {
            try
            {
                targetRoot = App.MainWindowInstance?.Content?.XamlRoot;
            }
            catch
            {
                // Headless test context or early initialization
            }
        }

        if (targetRoot == null)
        {
            Debug.WriteLine("[DialogService] No active XamlRoot available; returning ContentDialogResult.None.");
            return ContentDialogResult.None;
        }

        await _dialogLock.WaitAsync().ConfigureAwait(true);
        try
        {
            dialog.XamlRoot = targetRoot;
            Helpers.ThemeHelper.ApplyThemeToContentDialog(dialog);
            return await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[DialogService] Failed to show dialog: {ex.Message}");
            return ContentDialogResult.None;
        }
        finally
        {
            _dialogLock.Release();
        }
    }

    public Task<bool> ShowConfirmationAsync(string title, string content, string primaryButtonText = "OK", string closeButtonText = "Cancel")
    {
        return ShowConfirmationAsync(title, content, primaryButtonText, closeButtonText, null);
    }

    public async Task<bool> ShowConfirmationAsync(string title, string content, string primaryButtonText, string closeButtonText, XamlRoot? xamlRoot)
    {
        var targetRoot = xamlRoot ?? _defaultXamlRoot;
        if (targetRoot == null)
        {
            try
            {
                targetRoot = App.MainWindowInstance?.Content?.XamlRoot;
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }

        if (targetRoot == null)
        {
            Debug.WriteLine("[DialogService] No active XamlRoot available; returning false.");
            return false;
        }

        try
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = content,
                PrimaryButtonText = primaryButtonText,
                CloseButtonText = closeButtonText,
                DefaultButton = ContentDialogButton.Primary
            };

            var result = await ShowDialogAsync(dialog, targetRoot).ConfigureAwait(true);
            return result == ContentDialogResult.Primary;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[DialogService] Failed to create or show confirmation dialog: {ex.Message}");
            return false;
        }
    }

    public Task ShowMessageAsync(string title, string content, string closeButtonText = "OK")
    {
        return ShowMessageAsync(title, content, closeButtonText, null);
    }

    public async Task ShowMessageAsync(string title, string content, string closeButtonText, XamlRoot? xamlRoot)
    {
        var targetRoot = xamlRoot ?? _defaultXamlRoot;
        if (targetRoot == null)
        {
            try
            {
                targetRoot = App.MainWindowInstance?.Content?.XamlRoot;
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }

        if (targetRoot == null)
        {
            Debug.WriteLine("[DialogService] No active XamlRoot available; skipping message dialog.");
            return;
        }

        try
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = content,
                CloseButtonText = closeButtonText,
                DefaultButton = ContentDialogButton.Close
            };

            await ShowDialogAsync(dialog, targetRoot).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[DialogService] Failed to create or show message dialog: {ex.Message}");
        }
    }
}
