using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LumiereMediaPlayer.Services.Display
{
    public interface IVideoSurfaceController
    {
        bool Reparent(UIElement? element, Panel? targetPanel, int insertIndex = -1);
    }

    public sealed class VideoSurfaceController : IVideoSurfaceController
    {
        public bool Reparent(UIElement? element, Panel? targetPanel, int insertIndex = -1)
        {
            if (element == null || targetPanel == null) return false;

            try
            {
                if (element is FrameworkElement fe && fe.Parent == targetPanel)
                {
                    return true;
                }

                if (element is FrameworkElement current)
                {
                    if (current.Parent is Panel p)
                    {
                        p.Children.Remove(current);
                    }
                    else if (current.Parent is Border b)
                    {
                        b.Child = null;
                    }
                    else if (current.Parent is ContentControl cc)
                    {
                        cc.Content = null;
                    }

                    if (current.Parent == null && !targetPanel.Children.Contains(current))
                    {
                        if (insertIndex >= 0 && insertIndex <= targetPanel.Children.Count)
                        {
                            targetPanel.Children.Insert(insertIndex, current);
                        }
                        else
                        {
                            targetPanel.Children.Add(current);
                        }
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[VideoSurfaceController.Reparent] Error: {ex.Message}");
            }

            return false;
        }
    }
}
