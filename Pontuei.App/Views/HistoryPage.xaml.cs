using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Pontuei.App.Services;
using Pontuei.App.Services.Api;
using Pontuei.Shared.Dtos.Objects;
using Pontuei.Shared.Dtos.Requests;
using Pontuei.Shared.Dtos.Responses;
using Pontuei.Shared.Enums;

namespace Pontuei.App.Views;

public partial class HistoryPage : BasePage, IQueryAttributable, IRefreshOnResume
{
    private readonly TransactionApiService _transactionApi;

    // ── Estados da Página ─────────────────────────────────────────────────
    private bool _isLoading;
    public bool IsLoading
    {
        get => _isLoading;
        set
        {
            _isLoading = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsNotLoading));
            OnPropertyChanged(nameof(ShowFullLoading));
            OnPropertyChanged(nameof(HasNoTransactions));
            OnPropertyChanged(nameof(LoadMoreText));
        }
    }
    public bool IsNotLoading => !_isLoading;

    /// <summary>Big spinner only while the list is empty; "Carregar mais" shows its own state.</summary>
    public bool ShowFullLoading => _isLoading && Transactions.Count == 0;
    public bool HasNoTransactions => !_isLoading && Transactions.Count == 0;
    public string EmptyText => _currentLoyaltyProgramId.HasValue || Filters.Any(f => f.IsSelected)
        ? "Nenhuma transação encontrada com esses filtros."
        : "Quando uma compra tiver os pontos recebidos ou for contestada, ela aparece aqui.";
    public string LoadMoreText => _isLoading ? "Carregando..." : "Carregar mais";

    /// <summary>When the list on screen was loaded (null = never): reloads only if stale.</summary>
    private DataChangeTracker.Stamp? _loadedStamp;

    // ── Propriedades do Programa Selecionado ──────────────────────────────
    private string _selectedProgramName = "Todos";
    public string SelectedProgramName
    {
        get => _selectedProgramName;
        set { _selectedProgramName = value; OnPropertyChanged(); }
    }

    private string _selectedProgramLogo = string.Empty;
    public string SelectedProgramLogo
    {
        get => _selectedProgramLogo;
        set
        {
            _selectedProgramLogo = value;
            OnPropertyChanged();
            // Tanto HasProgramLogo quanto ShowProgramName dependem do Logo (não do Name),
            // então os dois precisam ser notificados aqui — não no setter de Name.
            OnPropertyChanged(nameof(HasProgramLogo));
            OnPropertyChanged(nameof(ShowProgramName));
        }
    }

    private Color _selectedProgramPrimaryColor = Color.FromArgb("#6B6B6B");
    public Color SelectedProgramPrimaryColor
    {
        get => _selectedProgramPrimaryColor;
        set { _selectedProgramPrimaryColor = value; OnPropertyChanged(); }
    }

    private Color _selectedProgramSecondaryColor = Color.FromArgb("#4A4A4A");
    public Color SelectedProgramSecondaryColor
    {
        get => _selectedProgramSecondaryColor;
        set { _selectedProgramSecondaryColor = value; OnPropertyChanged(); }
    }

    public bool HasProgramLogo => !string.IsNullOrWhiteSpace(SelectedProgramLogo);
    public bool ShowProgramName => string.IsNullOrWhiteSpace(SelectedProgramLogo);

    // ── Coleções ──────────────────────────────────────────────────────────
    public ObservableCollection<StatusFilterItem> Filters { get; } = [];
    public ObservableCollection<HistoryTransactionItem> Transactions { get; } = [];

    // Se você tiver um ID de programa selecionado atualmente
    private int? _currentLoyaltyProgramId = null;

    public HistoryPage(TransactionApiService transactionApi)
    {
        InitializeComponent();
        BindingContext = this;
        _transactionApi = transactionApi;

        SetupFilters();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        BottomNav?.SetActiveTab(Controls.BottomNavBar.NavTab.History);

        // Another account: start over without the previous user's filters.
        if (_loadedStamp is { } stamp && stamp.UserId != AuthService.CurrentUserId)
        {
            SetupFilters();
            UpdateSelectedProgram(null, "Todos", string.Empty, string.Empty, string.Empty);
        }

        // Returning from a transaction with nothing changed keeps the list, its loaded pages and
        // the scroll position; a new filter, a change made in the app or old data reloads it.
        if (DataChangeTracker.IsStale(_loadedStamp))
            await LoadTransactionsAsync();
    }

    /// <summary>
    /// Recebe de volta o resultado da ProgramSelectionPage (modo filtro), entregue
    /// via Shell.Current.GoToAsync("..", params) quando o usuário toca em
    /// "Aplicar filtro" ou "Exibir todos". Se os parâmetros não vierem de lá
    /// (ex: navegação normal pra tela), simplesmente ignora.
    /// </summary>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (!query.TryGetValue("selectedProgramName", out var nameObj)) return;

        int? programId = query.TryGetValue("selectedProgramId", out var idObj) && idObj is int id
            ? id
            : null;

        string name = nameObj as string ?? "Todos";
        string logo = query.TryGetValue("selectedProgramLogoUrl", out var logoObj) ? logoObj as string ?? string.Empty : string.Empty;
        string primaryColor = query.TryGetValue("selectedProgramPrimaryColor", out var primaryObj) ? primaryObj as string ?? string.Empty : string.Empty;
        string secondaryColor = query.TryGetValue("selectedProgramSecondaryColor", out var secondaryObj) ? secondaryObj as string ?? string.Empty : string.Empty;

        UpdateSelectedProgram(programId, name, logo, primaryColor, secondaryColor);
    }

    private void SetupFilters()
    {
        Filters.Clear();
        // Inicializa os filtros. Você pode mudar qual começa selecionado ajustando IsSelected
        Filters.Add(new StatusFilterItem { Name = "Atrasadas", Color = Color.FromArgb("#C0392B"), IsSelected = false });
        Filters.Add(new StatusFilterItem { Name = "Recebidas", Color = Color.FromArgb("#4E8A61"), IsSelected = false });
        Filters.Add(new StatusFilterItem { Name = "Contestadas", Color = Color.FromArgb("#6B6B6B"), IsSelected = false });
    }

    // ── Integração com API ────────────────────────────────────────────────

    private const int PageSize = 20;
    private int _currentPage;
    private int _loadVersion;

    private bool _hasMore;
    /// <summary>More pages available: shows the "Carregar mais" button.</summary>
    public bool HasMore
    {
        get => _hasMore;
        set { _hasMore = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// Loads the first page (<paramref name="append"/> = false) or the next one.
    /// Results of an older call (e.g. the user switched filters meanwhile) are discarded.
    /// </summary>
    private async Task LoadTransactionsAsync(bool append = false)
    {
        Guid? userId = AuthService.CurrentUserId;
        if (userId is null) return;

        int version = ++_loadVersion;
        int page = append ? _currentPage + 1 : 1;

        if (!append)
        {
            Transactions.Clear();
            HasMore = false;
            _loadedStamp = null;
            OnPropertyChanged(nameof(EmptyText));
        }
        IsLoading = true;

        try
        {
            var request = new GetTransactionsRequestDto
            {
                Page = page,
                Size = PageSize,
                // History = closed transactions only; open ones (pending/late) live on the home screen.
                Filters = new TransactionFiltersDto
                {
                    LoyaltyProgramId = _currentLoyaltyProgramId,
                    IsClosed = true
                }
            };

            switch (Filters.FirstOrDefault(f => f.IsSelected)?.Name)
            {
                case "Atrasadas": // points credited after the deadline
                    request.Filters.TransactionStatus = TransactionStatus.Received;
                    request.Filters.ReceivedLate = true;
                    break;
                case "Recebidas": // credited on time
                    request.Filters.TransactionStatus = TransactionStatus.Received;
                    request.Filters.ReceivedLate = false;
                    break;
                case "Contestadas":
                    request.Filters.TransactionStatus = TransactionStatus.Disputed;
                    break;
            }

            var response = await _transactionApi.GetTransactionsAsync(userId.Value, request);

            if (version != _loadVersion)
                return; // a newer load started while this one was running

            if (response.IsSuccess && response.Data != null)
            {
                foreach (var dto in response.Data.Transactions)
                {
                    bool received = dto.TransactionStatus == TransactionStatus.Received;

                    Transactions.Add(new HistoryTransactionItem
                    {
                        TransactionId = dto.TransactionId,
                        Description = dto.TransactionDescription,
                        Store = dto.TransactionStore,
                        ProgramLogo = AppConstants.ResolveStorageUrl(dto.LoyaltyProgram?.LoyaltyProgramLogoUrl),
                        // Received: what was actually credited; otherwise the estimate.
                        Points = received ? dto.TransactionActualReceivedPoints ?? dto.TransactionEstimatedPoints : dto.TransactionEstimatedPoints,
                        ExpectedDate = dto.Deadline,
                        // "Recebido" = when the points were credited (status date), not when the items arrived.
                        ReceivedDate = received ? dto.TransactionStatusUpdatedAt : null,
                        StatusColor = GetColorForTransaction(dto)
                    });
                }

                _currentPage = page;
                HasMore = page < response.Data.TotalPages;
                if (!append) _loadedStamp = DataChangeTracker.Current();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[HistoryPage] Erro ao carregar transações: {ex.Message}");
        }
        finally
        {
            if (version == _loadVersion)
                IsLoading = false;
        }
    }

    public async Task RefreshIfStaleAsync()
    {
        if (DataChangeTracker.IsStale(_loadedStamp))
            await LoadTransactionsAsync();
    }

    private async void OnLoadMoreClicked(object sender, EventArgs e)
    {
        if (IsLoading || !HasMore) return;
        await LoadTransactionsAsync(append: true);
    }

    // Same colours as the filter pills: credited late = red, on time = green, disputed = grey.
    private static Color GetColorForTransaction(TransactionDto dto)
    {
        if (dto.TransactionStatus == TransactionStatus.Received)
        {
            bool late = dto.TransactionStatusUpdatedAt is { } credited && credited > dto.Deadline;
            return Color.FromArgb(late ? "#C0392B" : "#4E8A61");
        }
        return Color.FromArgb("#6B6B6B");
    }

    // Método para ser chamado quando o usuário selecionar um programa no Switcher
    public void UpdateSelectedProgram(int? programId, string name, string logoUrl, string primaryHex, string secondaryHex)
    {
        // A different program: the OnAppearing that follows the return from the filter reloads.
        if (programId != _currentLoyaltyProgramId) _loadedStamp = null;
        _currentLoyaltyProgramId = programId;
        SelectedProgramName = name;
        SelectedProgramLogo = logoUrl;

        SelectedProgramPrimaryColor = string.IsNullOrWhiteSpace(primaryHex)
            ? Color.FromArgb("#6B6B6B")
            : Color.FromArgb(primaryHex.StartsWith('#') ? primaryHex : $"#{primaryHex}");

        SelectedProgramSecondaryColor = string.IsNullOrWhiteSpace(secondaryHex)
            ? Color.FromArgb("#4A4A4A")
            : Color.FromArgb(secondaryHex.StartsWith('#') ? secondaryHex : $"#{secondaryHex}");

        // No load here: the page's OnAppearing (which runs right after returning from the
        // program filter) reloads with the new program — loading twice could duplicate items.
    }

    // ── Filtros Animados ──────────────────────────────────────────────────

    private async void OnFilterTapped(object sender, TappedEventArgs e)
    {
        if (sender is not Border tappedBorder || e.Parameter is not StatusFilterItem tappedItem) return;

        var stack = (HorizontalStackLayout)tappedBorder.Parent;
        bool wasAlreadySelected = tappedItem.IsSelected;

        // Desmarca todos
        foreach (View child in stack.Children)
        {
            if (child is Border border && border.BindingContext is StatusFilterItem item && item.IsSelected)
            {
                item.IsSelected = false;
                AnimatePill(border, expand: false);
            }
        }

        // Se clicou em um que já estava marcado, ele apenas desmarca (limpa o filtro). 
        // Se for um novo, marca ele.
        if (!wasAlreadySelected)
        {
            tappedItem.IsSelected = true;
            AnimatePill(tappedBorder, expand: true);
        }

        // Dispara requisição com o novo filtro de status
        await LoadTransactionsAsync();
    }

    private void AnimatePill(Border border, bool expand)
    {
        if (border.Content is Label label)
        {
            if (expand) label.IsVisible = true;

            // Width changes once (a per-frame width animation re-lays out the whole page);
            // only the label's opacity is animated.
            border.WidthRequest = expand ? 115.0 : 24.0;
            var targetOpacity = expand ? 1.0 : 0.0;

            var animation = new Animation(v => label.Opacity = v, label.Opacity, targetOpacity, Easing.CubicOut);

            animation.Commit(border, "PillAnimation", length: 180, finished: (v, c) =>
            {
                if (!expand) label.IsVisible = false;
            });
        }
    }

    // ── Navegação ─────────────────────────────────────────────────────────

    private async void OnViewPendingTapped(object sender, TappedEventArgs e)
        => await Shell.Current.GoToAsync("//home");

    private async void OnChangeProgramTapped(object sender, TappedEventArgs e)
    {
        var navParams = new ShellNavigationQueryParameters
        {
            { "mode", nameof(ProgramSelectionMode.Filter) }
        };

        // Manda o programa atualmente selecionado pra vir pré-marcado na grade.
        // Se for null (filtro "Todos"), a tela de seleção já mostra "Exibir todos" marcado.
        if (_currentLoyaltyProgramId.HasValue)
            navParams["selectedProgramId"] = _currentLoyaltyProgramId.Value;

        await Shell.Current.GoToAsync("program-selection", navParams);
    }

    private async void OnTransactionTapped(object sender, TappedEventArgs e)
    {
        if (e.Parameter is not HistoryTransactionItem item) return;

        var navParams = new ShellNavigationQueryParameters
        {
            { "transactionId", item.TransactionId.ToString() }
        };

        await Shell.Current.GoToAsync("transaction-detail", navParams);
    }
}

// ── Modelos ───────────────────────────────────────────────────────────────

public class StatusFilterItem
{
    public required string Name { get; init; }
    public required Color Color { get; init; }
    public bool IsSelected { get; set; }
}

public class HistoryTransactionItem
{
    public Guid TransactionId { get; init; }
    public required string Description { get; init; }
    public required string Store { get; init; }
    public required string ProgramLogo { get; init; }
    public bool HasProgramLogo => !string.IsNullOrWhiteSpace(ProgramLogo);
    public required decimal Points { get; init; }
    public required Color StatusColor { get; init; }
    public required DateOnly? ExpectedDate { get; init; }
    public DateOnly? ReceivedDate { get; init; }

    public string FormattedPoints => $"{Points.ToString("N0", CultureInfo.GetCultureInfo("pt-BR"))} pts";
    public string FormattedExpected => $"Esperado: {ExpectedDate:dd/MM/yyyy}";
    public string FormattedReceived => ReceivedDate.HasValue ? $"Recebido: {ReceivedDate.Value:dd/MM/yyyy}" : string.Empty;
    public bool HasReceivedDate => ReceivedDate.HasValue;
}