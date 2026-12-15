using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Pontuei.App.Services;
using Pontuei.App.Services.Api;
using Pontuei.Shared.Dtos.Objects;
using Pontuei.Shared.Dtos.Responses;
using Pontuei.Shared.Enums;

namespace Pontuei.App.Views;

public partial class HomePage : BasePage, IRefreshOnResume
{
    // ── Serviços ──────────────────────────────────────────────────────────
    private readonly TransactionApiService _transactionApi;
    private readonly LoyaltyProgramsApiService _loyaltyProgramsApi;

    // ── Guard de onboarding ───────────────────────────────────────────────
    // static: sobrevive à re-criação da página pelo Shell sem fazer nova
    // chamada de rede a cada retorno à home.

    // ── Estado de censura ─────────────────────────────────────────────────
    private bool _isCensored;

    // ── Estado de carregamento ────────────────────────────────────────────
    private bool _isLoading;
    public bool IsLoading
    {
        get => _isLoading;
        private set { _isLoading = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsNotLoading)); }
    }
    public bool IsNotLoading => !_isLoading;

    /// <summary>When the dashboard on screen was loaded (null = never): reloads only if stale.</summary>
    private DataChangeTracker.Stamp? _loadedStamp;

    private bool _loadFailed;
    /// <summary>First load failed (offline, server down): shows a "try again" message instead of an empty screen.</summary>
    public bool LoadFailed
    {
        get => _loadFailed;
        private set { _loadFailed = value; OnPropertyChanged(); }
    }

    /// <summary>The selected card has no pending transaction: explains what to do instead of an empty list.</summary>
    public bool ShowEmptyTransactions => SelectedCard != null && CurrentTransactions.Count == 0 && CurrentGroups.Count == 0;

    // ── Coleções bindadas ─────────────────────────────────────────────────
    public ObservableCollection<DashboardCardItem> Cards { get; } = [];
    public ObservableCollection<DashboardTransactionItem> CurrentTransactions { get; } = [];
    public ObservableCollection<DashboardTransactionGroup> CurrentGroups { get; } = [];

    // ── HasGroups / HasSimpleList ─────────────────────────────────────────
    private bool _hasGroups;
    public bool HasGroups
    {
        get => _hasGroups;
        set
        {
            _hasGroups = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSimpleList));
        }
    }
    public bool HasSimpleList => !_hasGroups;

    // ── Pilha de cards (bordas dos próximos cards atrás do atual) ─────────
    public bool HasFirstPeek => Cards.Count > 1;
    public bool HasSecondPeek => Cards.Count > 2;
    public DashboardCardItem? NextCard { get; private set; }
    private DashboardCardItem? PreviousCard =>
        Cards.Count > 1 ? Cards[(_selectedCardIndex - 1 + Cards.Count) % Cards.Count] : null;

    // Back card at rest = first strip of the stack; at progress 1 it is exactly where the front card is.
    private const double BackCardRestScale = 0.93;
    private const double BackCardRestY = -19;
    // Third card = second strip: 12 px further up and narrower than the back card.
    private const double SecondCardRestScale = 0.86;
    private const double SecondCardRestY = -38;
    private int _selectedCardIndex;

    public DashboardCardItem? SelectedCard { get; private set; }
    public bool HasCards => SelectedCard != null;

    // ── Gesto do card (pilha estilo carteira) ─────────────────────────────
    private const double SwipeThreshold = 80;
    private bool _isCardAnimating;
    private DateTime _lastCardPanAt = DateTime.MinValue;
    private CancellationTokenSource? _panIdleCts;
    private double _panDx;

    // ── Construtor ────────────────────────────────────────────────────────
    public HomePage(TransactionApiService transactionApi,
                    LoyaltyProgramsApiService loyaltyProgramsApi)
    {
        try
        {
            InitializeComponent();
            BindingContext = this;
            _transactionApi = transactionApi;
            _loyaltyProgramsApi = loyaltyProgramsApi;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ERRO HomePage] {ex}");
            throw;
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    // CICLO DE VIDA
    // ════════════════════════════════════════════════════════════════════════

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        BottomNav.SetActiveTab(Controls.BottomNavBar.NavTab.Home);

        // Coming back from a transaction/settings with nothing changed keeps the screen as it was
        // (selected card, scroll); a change made in the app, another user or old data reloads it.
        if (DataChangeTracker.IsStale(_loadedStamp))
            await LoadDashboardAsync();
    }

    // ════════════════════════════════════════════════════════════════════════
    // GUARD DE ONBOARDING
    // ════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Loads the dashboard. Users without a favorite program (new accounts) are sent to onboarding.
    /// </summary>
    private async Task LoadDashboardAsync()
    {
        Guid? userId = AuthService.CurrentUserId;
        if (userId is null || _isLoadingDashboard) return;
        _isLoadingDashboard = true;

        // Another account's dashboard must never stay on screen.
        if (_loadedStamp?.UserId != userId)
            ClearDashboard();

        // Spinner only when there is nothing to show; a refresh keeps the current cards meanwhile.
        IsLoading = Cards.Count == 0;
        LoadFailed = false;

        try
        {
            ApiResponse<GetDashboardSummaryResponseDto> response =
                await _transactionApi.GetDashboardSummaryAsync(userId.Value);

            if (response.IsSuccess && response.Data != null)
            {
                // No favorite program yet (new account): go to onboarding.
                if (response.Data.TopPrograms.Count == 0)
                {
                    await Shell.Current.GoToAsync("program-selection", animate: false);
                    return;
                }

                ApplyDashboardSummary(response.Data);
                _loadedStamp = DataChangeTracker.Current();
            }
            else
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[HomePage] Dashboard falhou: {response.ErrorMessage}");
                LoadFailed = Cards.Count == 0;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[HomePage] LoadDashboardAsync erro: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
            _isLoadingDashboard = false;
        }
    }

    private bool _isLoadingDashboard;

    public async Task RefreshIfStaleAsync()
    {
        if (DataChangeTracker.IsStale(_loadedStamp))
            await LoadDashboardAsync();
    }

    private void ClearDashboard()
    {
        Cards.Clear();
        CurrentTransactions.Clear();
        CurrentGroups.Clear();
        SelectedCard = null;
        _selectedCardIndex = 0;
        OnPropertyChanged(nameof(SelectedCard));
        OnPropertyChanged(nameof(HasCards));
        OnPropertyChanged(nameof(ShowEmptyTransactions));
    }

    private async void OnRetryLoadTapped(object sender, TappedEventArgs e) => await LoadDashboardAsync();

    private void ApplyDashboardSummary(GetDashboardSummaryResponseDto summary)
    {
        // Stay on the card the user was looking at (e.g. after adding a transaction to it).
        int? previousProgramId = SelectedCard?.LoyaltyProgram?.LoyaltyProgramId;
        bool previousWasOthers = SelectedCard?.IsOthersCard == true;

        ClearDashboard();

        foreach (DashboardProgramCardDto programCard in summary.TopPrograms)
            Cards.Add(DashboardCardItem.FromProgramCard(programCard));

        if (summary.Others.PendingTransactions.Count > 0 || summary.Others.TotalPendingPoints > 0)
            Cards.Add(DashboardCardItem.FromOthersCard(summary.Others));

        foreach (DashboardCardItem card in Cards)
            card.IsCensored = _isCensored;

        if (Cards.Count == 0) return;

        int index = Cards.ToList().FindIndex(c => previousWasOthers
            ? c.IsOthersCard
            : previousProgramId != null && c.LoyaltyProgram?.LoyaltyProgramId == previousProgramId);

        ResetCardTransforms();
        SelectCard(Math.Max(index, 0));
    }

    // ════════════════════════════════════════════════════════════════════════
    // INTERAÇÕES DO CAROUSEL
    // ════════════════════════════════════════════════════════════════════════

    private async void OnCardPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        if (Cards.Count < 2 || _isCardAnimating) return;

        switch (e.StatusType)
        {
            case GestureStatus.Running:
                _panDx = e.TotalX;
                ApplyDragPose(_panDx);
                _lastCardPanAt = DateTime.UtcNow;
                WatchForAbandonedPan();
                break;

            case GestureStatus.Completed:
            case GestureStatus.Canceled:
                await FinishCardPanAsync();
                break;
        }
    }

    // The stack itself never changes during a drag (only after a swap):
    //  · left  → the front card follows the finger and the next one (under it) grows into place;
    //  · right → the previous card comes back in from the left, on top, while the front card
    //            sinks into the first strip of the stack.
    private void ApplyDragPose(double dx)
    {
        double p = Math.Min(Math.Abs(dx) / CardStackWidth, 1);

        if (dx <= 0)
        {
            // Every card moves one step forward, proportionally to the drag.
            IncomingCard.TranslationX = -OffscreenX;
            SetPose(FrontCard, 1, 0);
            FrontCard.TranslationX = dx;
            SetPose(BackCard, Lerp(BackCardRestScale, 1, p), Lerp(BackCardRestY, 0, p));
            SetPose(SecondCard, Lerp(SecondCardRestScale, BackCardRestScale, p), Lerp(SecondCardRestY, BackCardRestY, p));
            SecondCard.Opacity = 1;
        }
        else
        {
            // The previous card comes in on top; every card in the stack moves one step back.
            if (!ReferenceEquals(IncomingCard.BindingContext, PreviousCard))
                IncomingCard.BindingContext = PreviousCard;

            IncomingCard.TranslationX = dx - OffscreenX;
            FrontCard.TranslationX = 0;
            SetPose(FrontCard, Lerp(1, BackCardRestScale, p), Lerp(0, BackCardRestY, p));
            SetPose(BackCard, Lerp(BackCardRestScale, SecondCardRestScale, p), Lerp(BackCardRestY, SecondCardRestY, p));
            SetPose(SecondCard, SecondCardRestScale, SecondCardRestY);
            SecondCard.Opacity = 1 - p;
        }
    }

    private static double Lerp(double from, double to, double t) => from + (to - from) * t;

    private static void SetPose(VisualElement card, double scale, double y)
    {
        card.Scale = scale;
        card.TranslationY = y;
    }

    private static Task AnimatePoseAsync(VisualElement card, double scale, double x, double y, uint length) =>
        Task.WhenAll(
            card.ScaleToAsync(scale, length, Easing.CubicOut),
            card.TranslateToAsync(x, y, length, Easing.CubicOut));

    // Safety net: if Android never delivers Completed/Canceled (e.g. the page's ScrollView
    // takes over the touch on a diagonal drag), settle the card once the events stop.
    private void WatchForAbandonedPan()
    {
        _panIdleCts?.Cancel();
        _panIdleCts = new CancellationTokenSource();
        CancellationToken token = _panIdleCts.Token;

        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(400), async () =>
        {
            if (!token.IsCancellationRequested)
                await FinishCardPanAsync();
        });
    }

    private async Task FinishCardPanAsync()
    {
        _panIdleCts?.Cancel();
        _lastCardPanAt = DateTime.UtcNow;
        if (_isCardAnimating) return;

        // Android reports TotalX = 0 on Completed: use the last position seen while running.
        double dx = _panDx;
        _panDx = 0;
        if (dx == 0) return;

        _isCardAnimating = true;
        try
        {
            if (Math.Abs(dx) < SwipeThreshold)
            {
                await Task.WhenAll(
                    AnimatePoseAsync(FrontCard, 1, 0, 0, 160),
                    AnimatePoseAsync(BackCard, BackCardRestScale, 0, BackCardRestY, 160),
                    AnimatePoseAsync(SecondCard, SecondCardRestScale, 0, SecondCardRestY, 160),
                    SecondCard.FadeToAsync(1, 160),
                    IncomingCard.TranslateToAsync(-OffscreenX, 0, 160, Easing.CubicOut));
                return;
            }

            bool toNext = dx < 0;
            if (toNext)
            {
                // Front leaves to the left; back → front; second strip → first strip.
                await Task.WhenAll(
                    FrontCard.TranslateToAsync(-OffscreenX, 0, 200, Easing.CubicOut),
                    AnimatePoseAsync(BackCard, 1, 0, 0, 200),
                    AnimatePoseAsync(SecondCard, BackCardRestScale, 0, BackCardRestY, 200));
                SelectCard((_selectedCardIndex + 1) % Cards.Count);
            }
            else
            {
                // Previous slides in on top; front → first strip; first strip → second strip.
                await Task.WhenAll(
                    IncomingCard.TranslateToAsync(0, 0, 200, Easing.CubicOut),
                    AnimatePoseAsync(FrontCard, BackCardRestScale, 0, BackCardRestY, 200),
                    AnimatePoseAsync(BackCard, SecondCardRestScale, 0, SecondCardRestY, 200),
                    SecondCard.FadeToAsync(0, 200));
                SelectCard((_selectedCardIndex - 1 + Cards.Count) % Cards.Count);
            }

            // Each view now shows, in its rest pose, exactly what the moving views were showing,
            // so resetting the transforms is invisible.
            ResetCardTransforms();

            // Going forward, a new card appears at the back of the stack: fade it in.
            if (toNext && HasSecondPeek)
            {
                SecondCard.Opacity = 0;
                _ = SecondCard.FadeToAsync(1, 180);
            }
        }
        finally
        {
            _isCardAnimating = false;
        }
    }

    private double CardStackWidth => CardStack.Width > 0 ? CardStack.Width : 400;
    private double OffscreenX => CardStackWidth * 1.1;

    private void ResetCardTransforms()
    {
        FrontCard.TranslationX = 0;
        SetPose(FrontCard, 1, 0);
        FrontCard.Opacity = 1;
        SetPose(BackCard, BackCardRestScale, BackCardRestY);
        SetPose(SecondCard, SecondCardRestScale, SecondCardRestY);
        SecondCard.Opacity = 1;
        IncomingCard.TranslationX = -OffscreenX;
    }

    private void ShowBackCard(DashboardCardItem? card)
    {
        if (!ReferenceEquals(BackCard.BindingContext, card))
            BackCard.BindingContext = card;
    }

    private void SelectCard(int index)
    {
        _selectedCardIndex = index;
        SelectedCard = Cards[index];
        OnPropertyChanged(nameof(SelectedCard));
        OnPropertyChanged(nameof(HasCards));
        UpdateSelectedCard(Cards[index]);
        UpdateCardStack();
    }

    private void UpdateCardStack()
    {
        int count = Cards.Count;
        NextCard = count > 1 ? Cards[(_selectedCardIndex + 1) % count] : null;
        ShowBackCard(NextCard);
        SecondCard.BindingContext = count > 2 ? Cards[(_selectedCardIndex + 2) % count] : null;
        OnPropertyChanged(nameof(NextCard));
        OnPropertyChanged(nameof(HasFirstPeek));
        OnPropertyChanged(nameof(HasSecondPeek));
    }

    private void UpdateSelectedCard(DashboardCardItem card)
    {
        BottomNav.CurrentProgram = card.LoyaltyProgram;
        ExpectedCountLabel.Text = "Transações esperadas:";

        if (card.IsOthersCard && card.Groups.Count > 0)
        {
            CurrentTransactions.Clear();
            CurrentGroups.Clear();

            foreach (var group in card.Groups)
            {
                for (int i = 0; i < group.Transactions.Count; i++)
                {
                    DashboardTransactionItem item = group.Transactions[i];
                    item.AccentColor = card.PrimaryColor;
                    item.IsCensored = _isCensored;
                    item.HasCardAbove = i > 0;
                }
                CurrentGroups.Add(group);
            }

            HasGroups = true;
            TransactionsList.IsVisible = false;
            GroupedTransactionsList.IsVisible = true;
        }
        else
        {
            CurrentGroups.Clear();
            CurrentTransactions.Clear();

            for (int i = 0; i < card.Transactions.Count; i++)
            {
                DashboardTransactionItem item = card.Transactions[i];
                item.AccentColor = card.PrimaryColor;
                item.IsCensored = _isCensored;
                item.HasCardAbove = i > 0;
                CurrentTransactions.Add(item);
            }

            HasGroups = false;
            TransactionsList.IsVisible = true;
            GroupedTransactionsList.IsVisible = false;
        }

        OnPropertyChanged(nameof(ShowEmptyTransactions));
    }

    // ════════════════════════════════════════════════════════════════════════
    // HANDLERS DE UI
    // ════════════════════════════════════════════════════════════════════════

    private async void OnToggleVisibilityTapped(object sender, TappedEventArgs e)
    {
        _isCensored = !_isCensored;

        foreach (var card in Cards)
            card.IsCensored = _isCensored;

        foreach (var transaction in CurrentTransactions)
            transaction.IsCensored = _isCensored;

        foreach (var group in CurrentGroups)
            foreach (var transaction in group.Transactions)
                transaction.IsCensored = _isCensored;

        await Task.CompletedTask;
    }

    private async void OnViewPastTransactionsTapped(object sender, TappedEventArgs e)
        => await Shell.Current.GoToAsync("//history");

    private async void OnCardTapped(object sender, TappedEventArgs e)
    {
        // A drag that ends on the card must not count as a tap.
        if (_isCardAnimating || (DateTime.UtcNow - _lastCardPanAt).TotalMilliseconds < 400) return;

        // The touch layer sits over the whole card, so the eye button (top-right corner,
        // 36 px inside a 24/20 padding) is hit-tested here.
        Point? p = e.GetPosition(CardTouchLayer);
        if (p is { } point && point.X >= CardTouchLayer.Width - 24 - 36 - 12 && point.Y <= 20 + 36 + 12)
        {
            OnToggleVisibilityTapped(sender, e);
            return;
        }

        await Shell.Current.GoToAsync("reorder-programs");
    }

    private async void OnTransactionTapped(object sender, TappedEventArgs e)
    {
        if (e.Parameter is not DashboardTransactionItem item) return;

        var navParams = new ShellNavigationQueryParameters
        {
            { "transactionId", item.TransactionId.ToString() }
        };

        await Shell.Current.GoToAsync("transaction-detail", navParams);
    }

    // ════════════════════════════════════════════════════════════════════════
    // HELPERS ESTÁTICOS (chamados por ProgramSelectionPage)
    // ════════════════════════════════════════════════════════════════════════
}

// ════════════════════════════════════════════════════════════════════════════
// VIEW MODELS (DashboardCardItem, DashboardTransactionItem, etc.)
// ════════════════════════════════════════════════════════════════════════════

public sealed class DashboardTransactionGroup
{
    public required string GroupName { get; init; }
    public required List<DashboardTransactionItem> Transactions { get; init; }
}

public sealed class DashboardCardItem : INotifyPropertyChanged
{
    public LoyaltyProgramDto? LoyaltyProgram { get; init; }
    public required string ProgramName { get; init; }
    public required string LogoUrl { get; init; }
    public required Color PrimaryColor { get; init; }
    public required Color SecondaryColor { get; init; }
    public required decimal TotalPendingPoints { get; init; }
    public required List<DashboardTransactionItem> Transactions { get; init; }
    public List<DashboardTransactionGroup> Groups { get; init; } = [];
    public bool IsOthersCard { get; init; }

    private bool _isCensored;
    public bool IsCensored
    {
        get => _isCensored;
        set
        {
            _isCensored = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FormattedPoints)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEyeOpenVisible)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEyeClosedVisible)));
        }
    }

    public string FormattedPoints => IsCensored
        ? "••••••"
        : TotalPendingPoints.ToString("N0", CultureInfo.GetCultureInfo("pt-BR"));

    public bool HasLogo => !IsOthersCard && !string.IsNullOrWhiteSpace(LogoUrl);
    public bool ShowProgramName => IsOthersCard || string.IsNullOrWhiteSpace(LogoUrl);
    public bool IsEyeOpenVisible => !IsCensored;
    public bool IsEyeClosedVisible => IsCensored;

    // Text sits on the gradient's centre (SecondaryColor): light brand colours (e.g. Smiles)
    // get dark text so the points stay readable.
    private bool HasLightCenter =>
        0.2126 * SecondaryColor.Red + 0.7152 * SecondaryColor.Green + 0.0722 * SecondaryColor.Blue > 0.6;
    public Color ContentColor => HasLightCenter ? Color.FromArgb("#1A1A1A") : Colors.White;
    public Color SubtleContentColor => HasLightCenter ? Color.FromArgb("#CC1A1A1A") : Color.FromArgb("#DDFFFFFF");
    public Color EyeBackgroundColor => HasLightCenter ? Color.FromArgb("#55000000") : Color.FromArgb("#33FFFFFF");

    public event PropertyChangedEventHandler? PropertyChanged;

    // ── Factories ─────────────────────────────────────────────────────────

    public static DashboardCardItem FromProgramCard(DashboardProgramCardDto card)
    {
        LoyaltyProgramDto p = card.LoyaltyProgram;
        return new DashboardCardItem
        {
            LoyaltyProgram = p,
            ProgramName = p.LoyaltyProgramName,
            LogoUrl = AppConstants.ResolveStorageUrl(p.LoyaltyProgramLogoUrl),
            PrimaryColor = ParseColor(p.LoyaltyProgramBrandPrimaryColor, "#3A6B4A"),
            SecondaryColor = ParseColor(p.LoyaltyProgramBrandSecondaryColor, "#2A5138"),
            TotalPendingPoints = card.TotalPendingPoints,
            Transactions = card.PendingTransactions
                .Select(DashboardTransactionItem.FromDto)
                .ToList(),
            IsOthersCard = false
        };
    }

    public static DashboardCardItem FromOthersCard(DashboardOthersCardDto card)
    {
        List<DashboardTransactionItem> allItems = card.PendingTransactions
            .Select(DashboardTransactionItem.FromDto)
            .ToList();

        List<DashboardTransactionGroup> groups = allItems
            .GroupBy(t => string.IsNullOrWhiteSpace(t.Source) ? "Outros" : t.Source)
            .Select(g => new DashboardTransactionGroup
            {
                GroupName = g.Key,
                Transactions = g.ToList()
            })
            .ToList();

        return new DashboardCardItem
        {
            LoyaltyProgram = null,
            ProgramName = "Outros",
            LogoUrl = string.Empty,
            PrimaryColor = Color.FromArgb("#6B6B6B"),
            SecondaryColor = Color.FromArgb("#4A4A4A"),
            TotalPendingPoints = card.TotalPendingPoints,
            Transactions = allItems,
            Groups = groups,
            IsOthersCard = true
        };
    }

    private static Color ParseColor(string? hex, string fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return Color.FromArgb(fallback);
        try { return Color.FromArgb(hex.StartsWith('#') ? hex : $"#{hex}"); }
        catch { return Color.FromArgb(fallback); }
    }
}

public sealed class DashboardTransactionItem : INotifyPropertyChanged
{
    public Guid TransactionId { get; init; }
    public required string Description { get; init; }
    public required string Store { get; init; }
    public required decimal EstimatedPoints { get; init; }
    public bool IsOverdue { get; init; }
    public required DateOnly PurchaseDate { get; init; }
    public string? Source { get; init; }   // nome do programa — usado no card "Outros"

    // Late: the white card sits on a red one, shifted right → thick red edge on the left,
    // thin on the other sides (TransactionCardView). Its own shadow is off: the red layer glows.
    public Thickness CardInset => IsOverdue ? new Thickness(6, 2, 6, 2) : new Thickness(0);

    // A card below another one gets a soft grey fade at the top, as if the card above cast its
    // shadow on it. One brush per item: brushes are elements and must not be shared between views.
    private bool _hasCardAbove;
    public bool HasCardAbove
    {
        get => _hasCardAbove;
        set
        {
            if (_hasCardAbove == value) return;
            _hasCardAbove = value;
            _cardBackground = null;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CardBackground)));
        }
    }

    private Brush? _cardBackground;
    public Brush CardBackground => _cardBackground ??= HasCardAbove
        ? new LinearGradientBrush(
            new GradientStopCollection
            {
                new GradientStop(Color.FromArgb("#E4E1E1"), 0f),
                new GradientStop(Colors.White, 0.28f)
            },
            new Point(0, 0), new Point(0, 1))
        : new SolidColorBrush(Colors.White);
    public float CardShadowOpacity => IsOverdue ? 0f : 0.3f;
    public string StoreDisplay => string.IsNullOrWhiteSpace(Source) ? Store : $"{Store} • {Source}";
    public string FormattedDate => PurchaseDate.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("pt-BR"));

    private Color _accentColor = Color.FromArgb("#3A6B4A");
    public Color AccentColor
    {
        get => _accentColor;
        set { _accentColor = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AccentColor))); }
    }

    private bool _isCensored;
    public bool IsCensored
    {
        get => _isCensored;
        set
        {
            _isCensored = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FormattedPoints)));
        }
    }

    public string FormattedPoints => IsCensored
        ? "••••"
        : $"{EstimatedPoints.ToString("N0", CultureInfo.GetCultureInfo("pt-BR"))} pts";

    public event PropertyChangedEventHandler? PropertyChanged;

    public static DashboardTransactionItem FromDto(TransactionDto dto) =>
        new()
        {
            TransactionId = dto.TransactionId,
            Description = dto.TransactionDescription,
            Store = dto.TransactionStore,
            EstimatedPoints = dto.TransactionEstimatedPoints,
            PurchaseDate = dto.TransactionPurchaseDate,
            Source = dto.LoyaltyProgram?.LoyaltyProgramName,
            // Late (flagged by the daily job) or Pending past the deadline → red border on the home cards.
            IsOverdue = dto.IsOverdue || dto.TransactionStatus == TransactionStatus.Late
        };
}
