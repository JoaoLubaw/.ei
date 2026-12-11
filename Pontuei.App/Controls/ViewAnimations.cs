namespace Pontuei.App.Controls;

/// <summary>Small, cheap animations shared by the pages (transform/opacity only — no layout or brush changes per frame).</summary>
public static class ViewAnimations
{
    /// <summary>
    /// Quick "pressed" pulse. Fire-and-forget (<c>_ = button.PressAsync();</c>) so the action
    /// behind the button starts immediately instead of waiting for the animation.
    /// </summary>
    public static async Task PressAsync(this VisualElement view)
    {
        await view.ScaleToAsync(0.96, 60, Easing.CubicOut);
        await view.ScaleToAsync(1.0, 90, Easing.CubicOut);
    }
}
