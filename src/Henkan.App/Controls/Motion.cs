using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace Henkan.App.Controls;

/// <summary>
/// The app's motion, in one place so that it follows Windows' "Animation effects" switch.
/// </summary>
/// <remarks>
/// XAML's own theme transitions already honour that switch. Composition implicit animations do
/// not, so <see cref="FadeProperty"/> only attaches them while animations are on.
/// </remarks>
public static class Motion
{
    private static readonly UISettings Ui = new();

    /// <summary>True while Windows' "Animation effects" is on.</summary>
    public static bool Enabled => Ui.AnimationsEnabled;

    /// <summary>
    /// Fades and slides an element in when it becomes visible and out when it is collapsed,
    /// the way Windows Settings brings in a row that starts to apply. Not for anything inside a
    /// SettingsCard's content or a SettingsExpander's items: there the element never shows.
    /// </summary>
    public static readonly DependencyProperty FadeProperty = DependencyProperty.RegisterAttached(
        "Fade", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnFadeChanged));

    public static bool GetFade(UIElement element) => (bool)element.GetValue(FadeProperty);

    public static void SetFade(UIElement element, bool value) => element.SetValue(FadeProperty, value);

    /// <summary>The transition for a page change: a slide toward where the new page sits in the menu, or none.</summary>
    public static NavigationTransitionInfo PageTransition(int from, int to) =>
        !Enabled ? new SuppressNavigationTransitionInfo()
        : from < 0 || from == to ? new EntranceNavigationTransitionInfo()
        : new SlideNavigationTransitionInfo { Effect = to > from ? SlideNavigationTransitionEffect.FromRight : SlideNavigationTransitionEffect.FromLeft };

    // ponytail: decided when the element is set up; an element built while animations were on keeps
    // its fade if they are switched off later. Clear the implicit animations on UISettings.AnimationsEnabledChanged if that matters.
    private static void OnFadeChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not UIElement element || e.NewValue is not true || !Enabled)
        {
            return;
        }

        Compositor compositor = ElementCompositionPreview.GetElementVisual(element).Compositor;
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);

        // Fluent's decelerate curve to come in, accelerate to leave; leaving is quicker.
        ElementCompositionPreview.SetImplicitShowAnimation(
            element, Group(compositor, 0f, 1f, -8f, 0f, compositor.CreateCubicBezierEasingFunction(new(0f, 0f), new(0f, 1f)), 250));
        ElementCompositionPreview.SetImplicitHideAnimation(
            element, Group(compositor, 1f, 0f, 0f, -4f, compositor.CreateCubicBezierEasingFunction(new(1f, 0f), new(1f, 1f)), 120));
    }

    private static CompositionAnimationGroup Group(Compositor compositor, float fromOpacity, float toOpacity, float fromY, float toY, CompositionEasingFunction easing, int milliseconds)
    {
        TimeSpan duration = TimeSpan.FromMilliseconds(milliseconds);

        ScalarKeyFrameAnimation fade = compositor.CreateScalarKeyFrameAnimation();
        fade.Target = "Opacity";
        fade.InsertKeyFrame(0f, fromOpacity);
        fade.InsertKeyFrame(1f, toOpacity, easing);
        fade.Duration = duration;

        Vector3KeyFrameAnimation slide = compositor.CreateVector3KeyFrameAnimation();
        slide.Target = "Translation";
        slide.InsertKeyFrame(0f, new Vector3(0f, fromY, 0f));
        slide.InsertKeyFrame(1f, new Vector3(0f, toY, 0f), easing);
        slide.Duration = duration;

        CompositionAnimationGroup group = compositor.CreateAnimationGroup();
        group.Add(fade);
        group.Add(slide);
        return group;
    }
}
