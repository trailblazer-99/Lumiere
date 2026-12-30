using System;
using System.Collections.Generic;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Provides high-performance hardware-accelerated spring and natural motion animations 
/// for controls and cards throughout the application using Windows Composition APIs.
/// </summary>
public static class SpringAnimationHelper
{
    public static readonly DependencyProperty EnableHoverSpringProperty =
        DependencyProperty.RegisterAttached("EnableHoverSpring", typeof(bool), typeof(SpringAnimationHelper),
            new PropertyMetadata(false, OnEnableHoverSpringChanged));

    public static readonly DependencyProperty EnableItemIconSpringProperty =
        DependencyProperty.RegisterAttached("EnableItemIconSpring", typeof(bool), typeof(SpringAnimationHelper),
            new PropertyMetadata(false, OnEnableItemIconSpringChanged));

    public static readonly DependencyProperty HoverScaleProperty =
        DependencyProperty.RegisterAttached("HoverScale", typeof(double), typeof(SpringAnimationHelper),
            new PropertyMetadata(1.10));

    public static readonly DependencyProperty PressScaleProperty =
        DependencyProperty.RegisterAttached("PressScale", typeof(double), typeof(SpringAnimationHelper),
            new PropertyMetadata(0.92));

    public static readonly DependencyProperty DampingRatioProperty =
        DependencyProperty.RegisterAttached("DampingRatio", typeof(double), typeof(SpringAnimationHelper),
            new PropertyMetadata(0.56));

    public static readonly DependencyProperty PeriodMillisecondsProperty =
        DependencyProperty.RegisterAttached("PeriodMilliseconds", typeof(int), typeof(SpringAnimationHelper),
            new PropertyMetadata(115));

    public static readonly DependencyProperty CompanionTargetProperty =
        DependencyProperty.RegisterAttached("CompanionTarget", typeof(FrameworkElement), typeof(SpringAnimationHelper),
            new PropertyMetadata(null));

    public static bool GetEnableHoverSpring(DependencyObject obj) => (bool)obj.GetValue(EnableHoverSpringProperty);
    public static void SetEnableHoverSpring(DependencyObject obj, bool value) => obj.SetValue(EnableHoverSpringProperty, value);

    public static bool GetEnableItemIconSpring(DependencyObject obj) => (bool)obj.GetValue(EnableItemIconSpringProperty);
    public static void SetEnableItemIconSpring(DependencyObject obj, bool value) => obj.SetValue(EnableItemIconSpringProperty, value);

    public static double GetHoverScale(DependencyObject obj) => (double)obj.GetValue(HoverScaleProperty);
    public static void SetHoverScale(DependencyObject obj, double value) => obj.SetValue(HoverScaleProperty, value);

    public static double GetPressScale(DependencyObject obj) => (double)obj.GetValue(PressScaleProperty);
    public static void SetPressScale(DependencyObject obj, double value) => obj.SetValue(PressScaleProperty, value);

    public static double GetDampingRatio(DependencyObject obj) => (double)obj.GetValue(DampingRatioProperty);
    public static void SetDampingRatio(DependencyObject obj, double value) => obj.SetValue(DampingRatioProperty, value);

    public static int GetPeriodMilliseconds(DependencyObject obj) => (int)obj.GetValue(PeriodMillisecondsProperty);
    public static void SetPeriodMilliseconds(DependencyObject obj, int value) => obj.SetValue(PeriodMillisecondsProperty, value);

    public static FrameworkElement? GetCompanionTarget(DependencyObject obj) => (FrameworkElement?)obj.GetValue(CompanionTargetProperty);
    public static void SetCompanionTarget(DependencyObject obj, FrameworkElement? value) => obj.SetValue(CompanionTargetProperty, value);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DependencyObject, FrameworkElement> _iconCache = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, SavedZOrder> _elevatedZCache = new();

    private sealed class SavedZOrder
    {
        public bool HasLocalValue;
        public int PreviousZIndex;
    }

    private static void OnEnableHoverSpringChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameworkElement element)
        {
            DetachHoverSpringHandlers(element);

            if ((bool)e.NewValue)
            {
                AttachHoverSpringHandlers(element);
                element.Unloaded -= OnElementUnloaded;
                element.Unloaded += OnElementUnloaded;
            }
            else
            {
                element.Unloaded -= OnElementUnloaded;
            }
        }
    }

    private static void AttachHoverSpringHandlers(FrameworkElement element)
    {
        element.PointerEntered += OnElementPointerEntered;
        element.PointerExited += OnElementPointerExited;
        element.PointerPressed += OnElementPointerPressed;
        element.PointerReleased += OnElementPointerReleased;
        element.PointerCanceled += OnElementPointerCanceled;
        element.PointerCaptureLost += OnElementPointerCaptureLost;
        if (element is Control ctrl)
        {
            ctrl.IsEnabledChanged += OnElementIsEnabledChanged;
        }
    }

    private static void DetachHoverSpringHandlers(FrameworkElement element)
    {
        element.PointerEntered -= OnElementPointerEntered;
        element.PointerExited -= OnElementPointerExited;
        element.PointerPressed -= OnElementPointerPressed;
        element.PointerReleased -= OnElementPointerReleased;
        element.PointerCanceled -= OnElementPointerCanceled;
        element.PointerCaptureLost -= OnElementPointerCaptureLost;
        if (element is Control ctrl)
        {
            ctrl.IsEnabledChanged -= OnElementIsEnabledChanged;
        }
    }

    private static void OnElementUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            DetachHoverSpringHandlers(element);
            element.Loaded -= OnElementLoaded;
            element.Loaded += OnElementLoaded;
        }
    }

    private static void OnElementLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            element.Loaded -= OnElementLoaded;
            if (GetEnableHoverSpring(element))
            {
                DetachHoverSpringHandlers(element);
                AttachHoverSpringHandlers(element);
            }
        }
    }

    private static void OnEnableItemIconSpringChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameworkElement element)
        {
            DetachItemIconSpringHandlers(element);

            if ((bool)e.NewValue)
            {
                AttachItemIconSpringHandlers(element);
                element.Unloaded -= OnItemIconElementUnloaded;
                element.Unloaded += OnItemIconElementUnloaded;
            }
            else
            {
                element.Unloaded -= OnItemIconElementUnloaded;
            }
        }
    }

    private static void AttachItemIconSpringHandlers(FrameworkElement element)
    {
        element.PointerEntered += OnItemIconPointerEntered;
        element.PointerExited += OnItemIconPointerExited;
        element.PointerPressed += OnItemIconPointerPressed;
        element.PointerReleased += OnItemIconPointerReleased;
        element.PointerCanceled += OnItemIconPointerCanceled;
        element.PointerCaptureLost += OnItemIconPointerCaptureLost;
    }

    private static void DetachItemIconSpringHandlers(FrameworkElement element)
    {
        element.PointerEntered -= OnItemIconPointerEntered;
        element.PointerExited -= OnItemIconPointerExited;
        element.PointerPressed -= OnItemIconPointerPressed;
        element.PointerReleased -= OnItemIconPointerReleased;
        element.PointerCanceled -= OnItemIconPointerCanceled;
        element.PointerCaptureLost -= OnItemIconPointerCaptureLost;
    }

    private static void OnItemIconElementUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            DetachItemIconSpringHandlers(element);
            element.Loaded -= OnItemIconElementLoaded;
            element.Loaded += OnItemIconElementLoaded;
        }
    }

    private static void OnItemIconElementLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            element.Loaded -= OnItemIconElementLoaded;
            if (GetEnableItemIconSpring(element))
            {
                DetachItemIconSpringHandlers(element);
                AttachItemIconSpringHandlers(element);
            }
        }
    }

    private static float ResolveHoverPopScale(FrameworkElement element, float configuredScale)
    {
        double w = element.ActualWidth > 0 ? element.ActualWidth : element.RenderSize.Width;
        double h = element.ActualHeight > 0 ? element.ActualHeight : element.RenderSize.Height;
        double minDim = Math.Min(w, h);
        // Keep compact buttons crisp and uniform (~1.08x) around exact center so they pop cleanly without crowding neighbors.
        if (Math.Abs(configuredScale - 1.05f) < 0.002f && minDim > 0 && minDim <= 56.0)
        {
            return 1.08f;
        }
        return configuredScale;
    }

    private static void SetElevatedZIndex(FrameworkElement element, bool elevate)
    {
        try
        {
            if (elevate)
            {
                if (!_elevatedZCache.TryGetValue(element, out _))
                {
                    bool hasLocal = element.ReadLocalValue(Canvas.ZIndexProperty) != DependencyProperty.UnsetValue;
                    int prevZ = Canvas.GetZIndex(element);
                    _elevatedZCache.Add(element, new SavedZOrder { HasLocalValue = hasLocal, PreviousZIndex = prevZ });
                    Canvas.SetZIndex(element, Math.Max(prevZ + 20, 20));
                }
            }
            else if (_elevatedZCache.TryGetValue(element, out var saved))
            {
                _elevatedZCache.Remove(element);
                if (saved.HasLocalValue)
                {
                    Canvas.SetZIndex(element, saved.PreviousZIndex);
                }
                else
                {
                    element.ClearValue(Canvas.ZIndexProperty);
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void AnimateElementAndCompanion(
        FrameworkElement element,
        float targetScale,
        float dampingRatio,
        int periodMilliseconds,
        bool elevateZ)
    {
        SetElevatedZIndex(element, elevateZ);
        AnimateSpringScale(element, targetScale, dampingRatio, periodMilliseconds);
        if (GetCompanionTarget(element) is FrameworkElement companion)
        {
            AnimateSpringScale(companion, targetScale, dampingRatio, periodMilliseconds);
        }
    }

    public static void AnimateHoverCompanion(FrameworkElement element, FrameworkElement companion, double widthHint, double heightHint)
    {
        float hoverScale = ResolveHoverPopScale(element, (float)GetHoverScale(element));
        float damping = (float)GetDampingRatio(element);
        int periodMs = GetPeriodMilliseconds(element);
        AnimateSpringScale(companion, hoverScale, damping, periodMs, (float)widthHint, (float)heightHint);
    }

    public static void ResetVisualScaleImmediate(FrameworkElement element)
    {
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            if (visual == null) return;
            visual.StopAnimation("Scale");
            visual.Scale = Vector3.One;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    /// <summary>
    /// Glides a shared indicator smoothly from its previous Canvas coordinates to its new resting
    /// position using a GPU-composited Translation spring (zero XAML layout thrash), independent
    /// of hover Scale animations.
    /// </summary>
    public static void AnimateGlideTranslation(
        FrameworkElement indicator,
        float startDeltaX,
        float startDeltaY,
        float dampingRatio = 0.86f,
        int periodMilliseconds = 58)
    {
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(indicator, true);
            var visual = ElementCompositionPreview.GetElementVisual(indicator);
            if (visual == null) return;
            var compositor = visual.Compositor;
            if (compositor == null) return;

            if (!ThemeHelper.IsAnimationEnabled ||
                !float.IsFinite(startDeltaX) || !float.IsFinite(startDeltaY) ||
                (MathF.Abs(startDeltaX) < 0.5f && MathF.Abs(startDeltaY) < 0.5f))
            {
                visual.StopAnimation("Translation");
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
                return;
            }

            var spring = compositor.CreateSpringVector3Animation();
            spring.Target = "Translation";
            spring.InitialValue = new Vector3(startDeltaX, startDeltaY, 0f);
            spring.FinalValue = Vector3.Zero;
            spring.DampingRatio = Math.Clamp(dampingRatio, 0.5f, 1.0f);
            spring.Period = TimeSpan.FromMilliseconds(Math.Clamp(periodMilliseconds, 25, 250));
            visual.StartAnimation("Translation", spring);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public static void ResetVisualTranslationImmediate(FrameworkElement element)
    {
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            var visual = ElementCompositionPreview.GetElementVisual(element);
            if (visual == null) return;
            visual.StopAnimation("Translation");
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void OnElementPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            float hoverScale = ResolveHoverPopScale(element, (float)GetHoverScale(element));
            float damping = (float)GetDampingRatio(element);
            int periodMs = GetPeriodMilliseconds(element);
            AnimateElementAndCompanion(element, hoverScale, damping, periodMs, elevateZ: true);
        }
    }

    private static void OnElementPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            float damping = MathF.Max((float)GetDampingRatio(element), 0.70f);
            int periodMs = Math.Max(GetPeriodMilliseconds(element), 130);
            AnimateElementAndCompanion(element, 1.0f, damping, periodMs, elevateZ: false);
        }
    }

    private static void OnElementPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            float pressScale = (float)GetPressScale(element);
            float damping = MathF.Max((float)GetDampingRatio(element), 0.72f);
            int periodMs = Math.Min(GetPeriodMilliseconds(element), 95);
            AnimateElementAndCompanion(element, pressScale, damping, periodMs, elevateZ: true);
        }
    }

    private static void OnElementPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            bool isInside = false;
            try
            {
                var pt = e.GetCurrentPoint(element).Position;
                isInside = pt.X >= 0 && pt.X <= element.ActualWidth && pt.Y >= 0 && pt.Y <= element.ActualHeight;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            float targetScale = isInside ? ResolveHoverPopScale(element, (float)GetHoverScale(element)) : 1.0f;
            float damping = isInside ? (float)GetDampingRatio(element) : MathF.Max((float)GetDampingRatio(element), 0.70f);
            int periodMs = GetPeriodMilliseconds(element);
            AnimateElementAndCompanion(element, targetScale, damping, periodMs, elevateZ: isInside);
        }
    }

    private static void OnElementPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            float damping = MathF.Max((float)GetDampingRatio(element), 0.70f);
            int periodMs = Math.Max(GetPeriodMilliseconds(element), 130);
            AnimateElementAndCompanion(element, 1.0f, damping, periodMs, elevateZ: false);
        }
    }

    private static void OnElementPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            float damping = MathF.Max((float)GetDampingRatio(element), 0.70f);
            int periodMs = Math.Max(GetPeriodMilliseconds(element), 130);
            AnimateElementAndCompanion(element, 1.0f, damping, periodMs, elevateZ: false);
        }
    }

    private static void OnElementIsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement element && element is Control ctrl && !ctrl.IsEnabled)
        {
            float damping = MathF.Max((float)GetDampingRatio(element), 0.70f);
            int periodMs = Math.Max(GetPeriodMilliseconds(element), 130);
            AnimateElementAndCompanion(element, 1.0f, damping, periodMs, elevateZ: false);
        }
    }

    private static void OnItemIconPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is DependencyObject parent)
        {
            var icon = FindIconElement(parent);
            if (icon != null)
            {
                float hoverScale = ResolveHoverPopScale(icon, (float)GetHoverScale(parent));
                float damping = (float)GetDampingRatio(parent);
                int periodMs = GetPeriodMilliseconds(parent);
                AnimateSpringScale(icon, hoverScale, damping, periodMs);
            }
        }
    }

    private static void OnItemIconPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is DependencyObject parent)
        {
            var icon = FindIconElement(parent);
            if (icon != null)
            {
                float damping = MathF.Max((float)GetDampingRatio(parent), 0.70f);
                int periodMs = GetPeriodMilliseconds(parent);
                AnimateSpringScale(icon, 1.0f, damping, periodMs);
            }
        }
    }

    private static void OnItemIconPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is DependencyObject parent)
        {
            var icon = FindIconElement(parent);
            if (icon != null)
            {
                float pressScale = (float)GetPressScale(parent);
                float damping = MathF.Max((float)GetDampingRatio(parent), 0.72f);
                int periodMs = Math.Min(GetPeriodMilliseconds(parent), 95);
                AnimateSpringScale(icon, pressScale, damping, periodMs);
            }
        }
    }

    private static void OnItemIconPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (sender is DependencyObject parent)
        {
            var icon = FindIconElement(parent);
            if (icon != null)
            {
                bool isInside = false;
                if (parent is FrameworkElement fe)
                {
                    try
                    {
                        var pt = e.GetCurrentPoint(fe).Position;
                        isInside = pt.X >= 0 && pt.X <= fe.ActualWidth && pt.Y >= 0 && pt.Y <= fe.ActualHeight;
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }

                float hoverScale = ResolveHoverPopScale(icon, (float)GetHoverScale(parent));
                float targetScale = isInside ? hoverScale : 1.0f;
                float damping = (float)GetDampingRatio(parent);
                int periodMs = GetPeriodMilliseconds(parent);
                AnimateSpringScale(icon, targetScale, damping, periodMs);
            }
        }
    }

    private static void OnItemIconPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (sender is DependencyObject parent)
        {
            var icon = FindIconElement(parent);
            if (icon != null)
            {
                float damping = (float)GetDampingRatio(parent);
                int periodMs = GetPeriodMilliseconds(parent);
                AnimateSpringScale(icon, 1.0f, damping, periodMs);
            }
        }
    }

    private static void OnItemIconPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (sender is DependencyObject parent)
        {
            var icon = FindIconElement(parent);
            if (icon != null)
            {
                float damping = (float)GetDampingRatio(parent);
                int periodMs = GetPeriodMilliseconds(parent);
                AnimateSpringScale(icon, 1.0f, damping, periodMs);
            }
        }
    }

    public static FrameworkElement? FindIconElement(DependencyObject parent)
    {
        if (parent == null) return null;

        if (_iconCache.TryGetValue(parent, out var cached) && cached != null)
        {
            return cached;
        }

        try
        {
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is FontIcon || child is SymbolIcon || child is AnimatedIcon || child is PathIcon || child is ImageIcon || child is Image)
                {
                    var found = child as FrameworkElement;
                    if (found != null)
                    {
                        _iconCache.AddOrUpdate(parent, found);
                    }
                    return found;
                }

                var nested = FindIconElement(child);
                if (nested != null)
                {
                    _iconCache.AddOrUpdate(parent, nested);
                    return nested;
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        return null;
    }

    public static void AnimateSpringScale(
        FrameworkElement element,
        float targetScale,
        float dampingRatio = 0.56f,
        int periodMilliseconds = 115,
        float widthHint = 0f,
        float heightHint = 0f)
    {
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            if (visual == null) return;

            float w = (float)(element.ActualWidth > 0 ? element.ActualWidth : (element.RenderSize.Width > 0 ? element.RenderSize.Width : widthHint));
            float h = (float)(element.ActualHeight > 0 ? element.ActualHeight : (element.RenderSize.Height > 0 ? element.RenderSize.Height : heightHint));
            if (w > 0 && h > 0)
            {
                visual.CenterPoint = new Vector3(w * 0.5f, h * 0.5f, 0f);
            }

            if (!ThemeHelper.IsAnimationEnabled)
            {
                visual.Scale = new Vector3(targetScale, targetScale, 1.0f);
                return;
            }

            var compositor = visual.Compositor;
            if (compositor == null) return;

            var springAnimation = compositor.CreateSpringVector3Animation();
            springAnimation.Target = "Scale";
            springAnimation.FinalValue = new Vector3(targetScale, targetScale, 1.0f);
            springAnimation.DampingRatio = Math.Clamp(dampingRatio, 0.25f, 1.0f);
            springAnimation.Period = TimeSpan.FromMilliseconds(Math.Clamp(periodMilliseconds, 50, 500));

            visual.StartAnimation("Scale", springAnimation);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public static void AttachInverseScaleExpression(UIElement target, UIElement source)
    {
        try
        {
            var targetVisual = ElementCompositionPreview.GetElementVisual(target);
            var sourceVisual = ElementCompositionPreview.GetElementVisual(source);
            var compositor = targetVisual.Compositor;

            var expressionAnim = compositor.CreateExpressionAnimation();
            expressionAnim.Expression = "Vector3(1/scaleElement.Scale.X, 1/scaleElement.Scale.Y, 1)";
            expressionAnim.Target = "Scale";
            expressionAnim.SetReferenceParameter("scaleElement", sourceVisual);

            targetVisual.StartAnimation("Scale", expressionAnim);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    /// <summary>
    /// Plays an elastic sparkle pop and rotational animation on the AI search toggle and its icon.
    /// </summary>
    public static void AnimateAiToggle(FrameworkElement? toggleButton, FrameworkElement? icon, bool isChecked)
    {
        try
        {
            if (!ThemeHelper.IsAnimationEnabled)
            {
                if (toggleButton != null)
                {
                    var btnVisual = ElementCompositionPreview.GetElementVisual(toggleButton);
                    if (btnVisual != null) btnVisual.Scale = Vector3.One;
                }
                if (icon != null)
                {
                    var iconVisual = ElementCompositionPreview.GetElementVisual(icon);
                    if (iconVisual != null)
                    {
                        iconVisual.Scale = Vector3.One;
                        iconVisual.RotationAngleInDegrees = 0.0f;
                    }
                }
                return;
            }

            if (toggleButton != null)
            {
                var btnVisual = ElementCompositionPreview.GetElementVisual(toggleButton);
                if (btnVisual != null)
                {
                    btnVisual.CenterPoint = new Vector3((float)(toggleButton.ActualWidth / 2), (float)(toggleButton.ActualHeight / 2), 0f);
                    var compositor = btnVisual.Compositor;
                    if (compositor != null)
                    {
                        var btnSpring = compositor.CreateSpringVector3Animation();
                        btnSpring.Target = "Scale";
                        btnSpring.InitialValue = isChecked ? new Vector3(0.85f, 0.85f, 1f) : new Vector3(0.92f, 0.92f, 1f);
                        btnSpring.FinalValue = new Vector3(1.0f, 1.0f, 1f);
                        btnSpring.DampingRatio = 0.45f;
                        btnSpring.Period = TimeSpan.FromMilliseconds(200);
                        btnVisual.StartAnimation("Scale", btnSpring);
                    }
                }
            }

            if (icon != null)
            {
                var iconVisual = ElementCompositionPreview.GetElementVisual(icon);
                if (iconVisual != null)
                {
                    iconVisual.CenterPoint = new Vector3((float)(icon.ActualWidth / 2), (float)(icon.ActualHeight / 2), 0f);
                    var compositor = iconVisual.Compositor;
                    if (compositor != null)
                    {
                        if (isChecked)
                        {
                            // Elastic pop & bounce
                            var scaleSpring = compositor.CreateSpringVector3Animation();
                            scaleSpring.Target = "Scale";
                            scaleSpring.InitialValue = new Vector3(0.4f, 0.4f, 1f);
                            scaleSpring.FinalValue = new Vector3(1.0f, 1.0f, 1f);
                            scaleSpring.DampingRatio = 0.4f;
                            scaleSpring.Period = TimeSpan.FromMilliseconds(220);
                            iconVisual.StartAnimation("Scale", scaleSpring);

                            // Sparkle spin animation
                            var rotAnim = compositor.CreateScalarKeyFrameAnimation();
                            rotAnim.Target = "RotationAngleInDegrees";
                            rotAnim.InsertKeyFrame(0.0f, -90.0f);
                            rotAnim.InsertKeyFrame(0.7f, 15.0f, compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1.0f)));
                            rotAnim.InsertKeyFrame(1.0f, 0.0f, compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1.0f)));
                            rotAnim.Duration = TimeSpan.FromMilliseconds(380);
                            iconVisual.StartAnimation("RotationAngleInDegrees", rotAnim);
                        }
                        else
                        {
                            // Smooth deactivate settle
                            var scaleSpring = compositor.CreateSpringVector3Animation();
                            scaleSpring.Target = "Scale";
                            scaleSpring.InitialValue = new Vector3(1.25f, 1.25f, 1f);
                            scaleSpring.FinalValue = new Vector3(1.0f, 1.0f, 1f);
                            scaleSpring.DampingRatio = 0.6f;
                            scaleSpring.Period = TimeSpan.FromMilliseconds(160);
                            iconVisual.StartAnimation("Scale", scaleSpring);

                            var rotAnim = compositor.CreateScalarKeyFrameAnimation();
                            rotAnim.Target = "RotationAngleInDegrees";
                            rotAnim.InsertKeyFrame(0.0f, 25.0f);
                            rotAnim.InsertKeyFrame(1.0f, 0.0f);
                            rotAnim.Duration = TimeSpan.FromMilliseconds(180);
                            iconVisual.StartAnimation("RotationAngleInDegrees", rotAnim);
                        }
                    }
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public static Brush GetAiCheckedIconBrush()
    {
        if (ThemeResourceHelper.TryGetThemeBrush("TextOnAccentFillColorPrimaryBrush", out var brush))
            return brush;
        bool isDark = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Dark;
        return new SolidColorBrush(isDark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black);
    }

    public static Brush GetAiUncheckedIconBrush()
    {
        if (ThemeResourceHelper.TryGetThemeBrush("AccentFillColorDefaultBrush", out var brush))
            return brush;
        return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 0, 120, 212));
    }

    /// <summary>
    /// Configures spring scaling animations on hover across a stack of buttons.
    /// </summary>
    /// <param name="buttons">The ordered vertical list of buttons.</param>
    /// <param name="step">The translation displacement multiplier.</param>
    /// <param name="hoverScale">Hover scale factor for spring animation (defaults to 1.08).</param>
    public static void SetupStackedAccordionButtons(IReadOnlyList<FrameworkElement> buttons, float step = 50f, float hoverScale = 1.08f)
    {
        if (buttons == null || buttons.Count == 0) return;

        try
        {
            for (int i = 0; i < buttons.Count; i++)
            {
                var btn = buttons[i];
                if (btn == null) continue;

                SetHoverScale(btn, hoverScale);
                SetEnableHoverSpring(btn, true);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpringAnimationHelper] SetupStackedAccordionButtons failed: {ex.Message}");
        }
    }
}
