using Pontuei.App.Controls;
using Pontuei.App.Services;

namespace Pontuei.App.Views;

public partial class SplashPage : ContentPage
{
    public SplashPage()
    {
        InitializeComponent();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        // 1. Garantees that the AuthService is initialized before checking IsAuthenticated
        await AuthService.InitializeAsync();

        //2. If the user is already authenticated, navigate directly to the main page
        if (AuthService.IsAuthenticated)
        {
            await NavigateToMain();
            return;
        }

        await PlayEntranceAnimation();
    }

    private async Task PlayEntranceAnimation()
    {
        // Staggered but overlapping: the whole entrance takes ~750 ms instead of ~2 s.
        Task logo = Task.WhenAll(
            LogoLabel.FadeToAsync(1, 450, Easing.CubicOut),
            LogoLabel.TranslateToAsync(0, 0, 450, Easing.CubicOut));

        await Task.Delay(150);
        Task headline = Task.WhenAll(
            HeadlineLabel.FadeToAsync(1, 400, Easing.CubicOut),
            HeadlineLabel.TranslateToAsync(0, 0, 400, Easing.CubicOut));

        await Task.Delay(150);
        Task button = Task.WhenAll(
            StartButton.FadeToAsync(1, 350, Easing.CubicOut),
            StartButton.TranslateToAsync(0, 0, 350, Easing.CubicOut));

        await Task.WhenAll(logo, headline, button);
    }

    private async void OnStartClicked(object sender, EventArgs e)
    {
        _ = StartButton.PressAsync();
        await Shell.Current.GoToAsync("//auth");
    }

    private static async Task NavigateToMain()
    {
        await Shell.Current.GoToAsync("//home");
    }
}