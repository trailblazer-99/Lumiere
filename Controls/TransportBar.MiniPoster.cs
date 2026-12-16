using System;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Controls;

/// <summary>
/// Pure layout and artwork selection helpers for the transport bar thumbnail/mini-preview slot.
/// </summary>
public static class TransportMiniPosterHelper
{
    public static (string? Url, bool PreferEmbeddedArtwork) ResolveArtworkSelection(
        MediaItem? track,
        CardOrientation orientation)
    {
        if (track == null)
        {
            return (null, false);
        }

        if (track.IsVideo && orientation == CardOrientation.Horizontal)
        {
            if (!string.IsNullOrWhiteSpace(track.BackdropUrl))
            {
                return (track.BackdropUrl, false);
            }
            if (track.Artwork != null)
            {
                return (null, true);
            }
            if (!string.IsNullOrWhiteSpace(track.PosterUrl))
            {
                return (track.PosterUrl, false);
            }
            return (null, false);
        }

        if (track.Artwork != null)
        {
            return (null, true);
        }
        if (!string.IsNullOrWhiteSpace(track.PosterUrl))
        {
            return (track.PosterUrl, false);
        }
        if (!string.IsNullOrWhiteSpace(track.BackdropUrl))
        {
            return (track.BackdropUrl, false);
        }
        return (null, false);
    }

    public static (double Width, double Height) ComputeDimensions(
        double targetHeight,
        bool isMiniVideoActive,
        bool isVideoTrack,
        CardOrientation orientation)
    {
        double targetWidth;
        if (isMiniVideoActive)
        {
            // Live mini video preview always renders as a 16:9 widescreen rectangle.
            targetWidth = Math.Round(targetHeight * 16.0 / 9.0);
        }
        else if (isVideoTrack)
        {
            // Static poster art when video is on-screen matches the selected poster/card orientation.
            targetWidth = orientation == CardOrientation.Horizontal
                ? Math.Round(targetHeight * 16.0 / 9.0)
                : Math.Round(targetHeight * 2.0 / 3.0);
        }
        else
        {
            // Music/audio album art and idle placeholder stay 1:1 square.
            targetWidth = targetHeight;
        }

        return (targetWidth, targetHeight);
    }
}
