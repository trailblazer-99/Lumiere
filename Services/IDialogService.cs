using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LumiereMediaPlayer.Services;

/// <summary>
/// Abstraction for invoking UI dialogs headlessly and decoupling ContentDialog from ViewModels.
/// </summary>
public interface IDialogService
{
    /// <summary>Sets the default XamlRoot used when dialogs are invoked without an explicit XamlRoot.</summary>
    void Initialize(XamlRoot? defaultXamlRoot);

    /// <summary>Shows a ContentDialog asynchronously with concurrency and XamlRoot protection.</summary>
    Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog, XamlRoot? xamlRoot = null);

    /// <summary>Shows a two-button confirmation dialog asynchronously.</summary>
    Task<bool> ShowConfirmationAsync(string title, string content, string primaryButtonText = "OK", string closeButtonText = "Cancel");

    /// <summary>Shows a two-button confirmation dialog asynchronously with explicit XamlRoot.</summary>
    Task<bool> ShowConfirmationAsync(string title, string content, string primaryButtonText, string closeButtonText, XamlRoot? xamlRoot);

    /// <summary>Shows a single-button information message dialog asynchronously.</summary>
    Task ShowMessageAsync(string title, string content, string closeButtonText = "OK");

    /// <summary>Shows a single-button information message dialog asynchronously with explicit XamlRoot.</summary>
    Task ShowMessageAsync(string title, string content, string closeButtonText, XamlRoot? xamlRoot);
}
