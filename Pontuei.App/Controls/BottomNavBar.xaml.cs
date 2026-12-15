using Pontuei.Shared.Dtos.Objects;

namespace Pontuei.App.Controls;

public partial class BottomNavBar : ContentView
{
    private static readonly Color GradientDark = Color.FromArgb("#343a46");
    private static readonly Color GradientLight = Color.FromArgb("#4E8A61");

    private NavTab _currentTab = NavTab.Home;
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
        ApplyTabState();
    }

    private Page? CurrentPage => Application.Current?.Windows.FirstOrDefault()?.Page;

    // ── Ação do FAB Atualizada ────────────────────────────────────────────
    private async void OnFabTapped(object sender, TappedEventArgs e)
    {
        if (_currentTab == NavTab.Home)
        {
            var navParams = new ShellNavigationQueryParameters();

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
        if (_currentTab == NavTab.History) return;
        await NavigateToTab(NavTab.History);
    }

    private async void OnViewNotificationsTapped(object sender, TappedEventArgs e)
    {
        if (_currentTab == NavTab.Notifications) return;
        await NavigateToTab(NavTab.Notifications);
    }

    private async Task NavigateToTab(NavTab tab)
    {
        // Each page has its own nav bar: the destination page sets its tab state on appearing,
        // so this one just switches instantly (an animation here would only compete with the
        // page transition).
        SetActiveTab(tab);

        if (tab == NavTab.Notifications) await Shell.Current.GoToAsync("//notifications");
        else if (tab == NavTab.History) await Shell.Current.GoToAsync("//history");
        else await Shell.Current.GoToAsync("//home");
    }

    public void SetActiveTab(NavTab tab)
    {
        _currentTab = tab;
        ApplyTabState();
    }

    private void ApplyTabState()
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

        NavGradientLeft.Color = isHistory ? GradientLight : GradientDark;
        NavGradientRight.Color = isNotifications ? GradientLight : GradientDark;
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