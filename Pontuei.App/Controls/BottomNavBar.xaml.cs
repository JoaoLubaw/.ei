using Pontuei.Shared.Dtos.Objects; // <-- Adicione isso para conhecer o LoyaltyProgramDto

namespace Pontuei.App.Controls;

public partial class BottomNavBar : ContentView
{
    private static readonly Color GradientDark = Color.FromArgb("#343a46");
    private static readonly Color GradientLight = Color.FromArgb("#4E8A61");

    private NavTab _currentTab = NavTab.Home;
    private bool _isAnimating;
    private int _unreadCount = 0;

    public enum NavTab { Home, Notifications, History, Details, Settings, ReorderPrograms }

    // ── Nova Propriedade Bindable para a Home repassar o Cartão ────────────
    public static readonly BindableProperty CurrentProgramProperty =
        BindableProperty.Create(nameof(CurrentProgram), typeof(LoyaltyProgramDto), typeof(BottomNavBar), null);

    public LoyaltyProgramDto? CurrentProgram
    {
        get => (LoyaltyProgramDto?)GetValue(CurrentProgramProperty);
        set => SetValue(CurrentProgramProperty, value);
    }

    public BottomNavBar()
    {
        InitializeComponent();
        ApplyTabState(animate: false);
    }

    private Page? CurrentPage => Application.Current?.Windows.FirstOrDefault()?.Page;

    // ── Ação do FAB Atualizada ────────────────────────────────────────────
    private async void OnFabTapped(object sender, TappedEventArgs e)
    {
        System.Diagnostics.Debug.WriteLine($"FAB Tapped! Current Tab: {_currentTab}");

        if (_currentTab == NavTab.Home)
        {
            var navParams = new Dictionary<string, object>();

            // Se a Home "injetou" o programa atual na NavBar, nós repassamos pra tela de criação
            if (CurrentProgram != null)
            {
                navParams.Add("SelectedProgram", CurrentProgram);
            }

            await Shell.Current.GoToAsync("transaction-detail", navParams);
        }
        else
        {
            await NavigateToTab(NavTab.Home);
        }
    }

    private async void OnViewPastTransactionsTapped(object sender, TappedEventArgs e)
    {
        if (_currentTab == NavTab.History || _isAnimating) return;
        await NavigateToTab(NavTab.History);
    }

    private async void OnViewNotificationsTapped(object sender, TappedEventArgs e)
    {
        if (_currentTab == NavTab.Notifications || _isAnimating) return;
        await NavigateToTab(NavTab.Notifications);
    }

    private async Task NavigateToTab(NavTab tab)
    {
        _currentTab = tab;
        _ = ApplyTabStateAsync(animate: true);

        if (tab == NavTab.Notifications) await Shell.Current.GoToAsync("//notifications");
        else if (tab == NavTab.History) await Shell.Current.GoToAsync("//history");
        else await Shell.Current.GoToAsync("//home");
    }

    private void ApplyTabState(bool animate)
    {
        bool isNotifications = _currentTab == NavTab.Notifications;
        NavGradientLeft.Color = GradientDark;
        NavGradientRight.Color = isNotifications ? GradientLight : GradientDark;

        BellIcon.IsVisible = !isNotifications;
        BellSelectedIcon.IsVisible = isNotifications;
        FabPlusLabel.IsVisible = !isNotifications;
        FabHomeIcon.IsVisible = isNotifications;
        RefreshBadgeVisibility();
    }

    private async Task ApplyTabStateAsync(bool animate)
    {
        bool isNotifications = _currentTab == NavTab.Notifications;
        bool isHistory = _currentTab == NavTab.History;

        HistoryIcon.IsVisible = !isHistory;
        HistorySelectedIcon.IsVisible = isHistory;
        BellIcon.IsVisible = !isNotifications;
        BellSelectedIcon.IsVisible = isNotifications;

        FabPlusLabel.IsVisible = _currentTab == NavTab.Home;
        FabHomeIcon.IsVisible = _currentTab != NavTab.Home;
        RefreshBadgeVisibility();

        var targetLeft = isHistory ? GradientLight : GradientDark;
        var targetRight = isNotifications ? GradientLight : GradientDark;

        if (!animate)
        {
            NavGradientLeft.Color = targetLeft;
            NavGradientRight.Color = targetRight;
            return;
        }

        _isAnimating = true;
        var startLeft = NavGradientLeft.Color;
        var startRight = NavGradientRight.Color;
        var tcs = new TaskCompletionSource<bool>();
        var animation = new Animation(progress =>
        {
            NavGradientLeft.Color = InterpolateColor(startLeft, targetLeft, progress);
            NavGradientRight.Color = InterpolateColor(startRight, targetRight, progress);
        }, 0, 1, Easing.CubicInOut);

        animation.Commit(this, "NavGradientAnimation", length: 150, finished: (_, _) => tcs.TrySetResult(true));
        await tcs.Task;

        NavGradientLeft.Color = targetLeft;
        NavGradientRight.Color = targetRight;
        _isAnimating = false;
    }

    private static Color InterpolateColor(Color from, Color to, double t) =>
        Color.FromRgba(
            from.Red + (to.Red - from.Red) * t,
            from.Green + (to.Green - from.Green) * t,
            from.Blue + (to.Blue - from.Blue) * t,
            from.Alpha + (to.Alpha - from.Alpha) * t);

    public async Task SetActiveTab(NavTab tab, bool animate = true)
    {
        _currentTab = tab;
        await ApplyTabStateAsync(animate);
    }

    public void UpdateUnreadBadge(int count)
    {
        _unreadCount = count;
        RefreshBadgeVisibility();
    }

    private void RefreshBadgeVisibility()
    {
        bool isNotifications = _currentTab == NavTab.Notifications;
        NotificationBadge.IsVisible = !isNotifications && _unreadCount > 0;
        if (_unreadCount > 0) NotificationBadgeLabel.Text = _unreadCount > 99 ? "99+" : _unreadCount.ToString();
    }
}