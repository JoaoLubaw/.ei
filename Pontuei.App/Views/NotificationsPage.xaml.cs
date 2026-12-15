using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Pontuei.App.Services;
using Pontuei.App.Services.Api;
using Pontuei.Shared.Dtos.Objects;
using Pontuei.Shared.Dtos.Requests;

namespace Pontuei.App.Views;

public partial class NotificationsPage : BasePage
{
    private readonly NotificationApiService _notificationApi;

    // ── Estado de Loading e Notificações ──────────────────────────────────
    private bool _isLoading;
    public bool IsLoading
    {
        get => _isLoading;
        set { _isLoading = value; OnPropertyChanged(); }
    }

    public ObservableCollection<NotificationItem> Notifications { get; } = [];

    private bool _hasNotifications;
    public bool HasNotifications
    {
        get => _hasNotifications;
        set { _hasNotifications = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasNoNotifications)); }
    }

    public bool HasNoNotifications => !_hasNotifications && !IsLoading;

    private bool _hasUnread;
    public bool HasUnread
    {
        get => _hasUnread;
        set { _hasUnread = value; OnPropertyChanged(); }
    }

    // ── Construtor ────────────────────────────────────────────────────────
    public NotificationsPage(NotificationApiService notificationApi)
    {
        InitializeComponent();
        BindingContext = this;
        _notificationApi = notificationApi;
    }

    // ── Ciclo de Vida ─────────────────────────────────────────────────────
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        BottomNav.SetActiveTab(Controls.BottomNavBar.NavTab.Notifications);

        // Carrega as notificações reais da API toda vez que a tela abrir
        await LoadNotificationsAsync();
    }

    // ── Integração com a API ──────────────────────────────────────────────

    private const int PageSize = 20;
    private int _currentPage;

    private bool _hasMore;
    /// <summary>More pages available: shows the "Carregar mais" button.</summary>
    public bool HasMore
    {
        get => _hasMore;
        set { _hasMore = value; OnPropertyChanged(); }
    }

    private async Task LoadNotificationsAsync(bool append = false)
    {
        Guid? userId = AuthService.CurrentUserId;
        if (userId == null || IsLoading) return;

        int page = append ? _currentPage + 1 : 1;
        IsLoading = true;

        try
        {
            var request = new GetNotificationsRequestDto { Page = page, Size = PageSize };
            var response = await _notificationApi.GetNotificationsAsync(userId.Value, request);

            if (response.IsSuccess && response.Data != null)
            {
                if (!append)
                    Notifications.Clear();

                foreach (var dto in response.Data.Notifications)
                    Notifications.Add(NotificationItem.FromDto(dto));

                _currentPage = page;
                HasMore = page < response.Data.TotalPages;
                RefreshState();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[NotificationsPage] Erro ao carregar notificações: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(HasNoNotifications)); // Re-avalia o estado vazio após o loading terminar
        }
    }

    private async void OnLoadMoreClicked(object sender, EventArgs e)
    {
        if (!HasMore) return;
        await LoadNotificationsAsync(append: true);
    }

    private async void OnNotificationTapped(object sender, TappedEventArgs e)
    {
        if (e.Parameter is not NotificationItem item) return;

        if (!item.IsRead)
        {
            try
            {
                var response = await _notificationApi.MarkAsReadAsync(item.NotificationId);
                if (response.IsSuccess)
                {
                    item.IsRead = true;
                    InvalidateUnreadBadge();
                    RefreshState();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[NotificationsPage] Erro ao marcar como lida: {ex.Message}");
            }
        }

        // Notifications about a transaction open it, so the user can update its status right away.
        if (item.TransactionId.HasValue)
        {
            await Shell.Current.GoToAsync("transaction-detail", new ShellNavigationQueryParameters
            {
                { "transactionId", item.TransactionId.Value.ToString() }
            });
        }
    }

    private async void OnMarkAllReadTapped(object sender, TappedEventArgs e)
    {
        Guid? userId = AuthService.CurrentUserId;
        if (userId == null) return;

        try
        {
            var request = new GetNotificationsRequestDto { Page = 1, Size = 50 };
            var response = await _notificationApi.MarkAllAsReadAsync(userId.Value, request);

            if (response.IsSuccess)
            {
                foreach (var n in Notifications)
                {
                    n.IsRead = true;
                }
                InvalidateUnreadBadge();
                RefreshState();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Erro] OnMarkAllReadTapped: {ex.Message}");
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    private void RefreshState()
    {
        HasNotifications = Notifications.Count > 0;
        HasUnread = Notifications.Any(n => !n.IsRead);
    }
}

// ── Model ─────────────────────────────────────────────────────────────────

public sealed class NotificationItem : INotifyPropertyChanged
{
    public required Guid NotificationId { get; init; }
    public Guid? TransactionId { get; init; }
    public required string Message { get; init; }
    public required decimal Points { get; init; }
    public DateTime CreatedAt { get; init; }

    private bool _isRead;
    public bool IsRead
    {
        get => _isRead;
        set
        {
            _isRead = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRead)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CardOpacity)));
        }
    }

    public double CardOpacity => IsRead ? 0.5 : 1.0;

    /// <summary>Notices without points (e.g. receipts about to be deleted) hide the "0 pts".</summary>
    public bool HasPoints => Points > 0;

    public string FormattedPoints =>
        $"{Points.ToString("N0", CultureInfo.GetCultureInfo("pt-BR"))} pts";

    /// <summary>"Hoje, 14:05", "Ontem, 09:12" or "03/12/2026" (device local time).</summary>
    public string FormattedDate
    {
        get
        {
            if (CreatedAt == default) return string.Empty;
            DateTime local = CreatedAt.Kind == DateTimeKind.Local ? CreatedAt : DateTime.SpecifyKind(CreatedAt, DateTimeKind.Utc).ToLocalTime();
            CultureInfo ptBr = CultureInfo.GetCultureInfo("pt-BR");
            if (local.Date == DateTime.Today) return $"Hoje, {local.ToString("HH:mm", ptBr)}";
            if (local.Date == DateTime.Today.AddDays(-1)) return $"Ontem, {local.ToString("HH:mm", ptBr)}";
            return local.ToString("dd/MM/yyyy", ptBr);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    // Factory method para converter o DTO que vem da API no modelo da tela
    public static NotificationItem FromDto(NotificationDto dto)
    {
        return new NotificationItem
        {
            NotificationId = dto.NotificationId,
            TransactionId = dto.TransactionId,
            Message = dto.NotificationMessage ?? "Você tem uma nova notificação.",
            Points = dto.NotificationPointsAmount ?? 0,
            CreatedAt = dto.NotificationCreatedAt,
            IsRead = dto.NotificationIsRead
        };
    }
}