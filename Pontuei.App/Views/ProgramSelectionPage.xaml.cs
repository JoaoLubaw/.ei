using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Pontuei.App.Services;
using Pontuei.App.Services.Api;
using Pontuei.Shared.Dtos.Objects;
using Pontuei.Shared.Dtos.Requests;
using Pontuei.Shared.Dtos.Responses;

namespace Pontuei.App.Views;

/// <summary>
/// Modo de operação da tela:
///   Onboarding – multi-seleção + persiste via API, navega pra home.
///   Filter     – seleção única, não persiste, devolve o programa pro HistoryPage.
///   Assign     – seleção única, não persiste, devolve o programa pro TransactionDetailPage.
/// </summary>
public enum ProgramSelectionMode
{
    Onboarding,
    Filter,
    Assign
}

public partial class ProgramSelectionPage : ContentPage, IQueryAttributable
{
    // ── Serviços ──────────────────────────────────────────────────────────
    private readonly LoyaltyProgramsApiService _loyaltyProgramsApi;

    // ── Modo / parâmetros de navegação ────────────────────────────────────
    private ProgramSelectionMode _mode = ProgramSelectionMode.Onboarding;
    private int? _preSelectedProgramId;

    // ── Estado de seleção ─────────────────────────────────────────────────
    private readonly List<ProgramSelectItem> _selectionOrder = [];
    private bool _isOtherSelected;

    /// <summary>
    /// The catalogue's generic "Outro" program: shown as the "Outro" option instead of a tile,
    /// and assigned to a transaction when that option is picked in Assign mode.
    /// </summary>
    private LoyaltyProgramDto? _otherProgram;

    // ── Estado de carregamento ────────────────────────────────────────────
    private bool _isLoading;
    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            _isLoading = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsNotLoading));
        }
    }
    public bool IsNotLoading => !_isLoading;

    // ── Textos contextuais ────────────────────────────────────────────────

    private string _headerEyebrow = "A gente precisa saber...";
    public string HeaderEyebrow
    {
        get => _headerEyebrow;
        set { _headerEyebrow = value; OnPropertyChanged(); }
    }

    private string _headerTitle = "Quais os seus principais sistemas de pontuação atualmente?";
    public string HeaderTitle
    {
        get => _headerTitle;
        set { _headerTitle = value; OnPropertyChanged(); }
    }

    private string _continueButtonText = "Continuar";
    public string ContinueButtonText
    {
        get => _continueButtonText;
        set { _continueButtonText = value; OnPropertyChanged(); }
    }

    private string _otherOptionLabel = "Outro";
    public string OtherOptionLabel
    {
        get => _otherOptionLabel;
        set { _otherOptionLabel = value; OnPropertyChanged(); }
    }

    private bool _isHeaderVisible = true;
    public bool IsHeaderVisible
    {
        get => _isHeaderVisible;
        set { _isHeaderVisible = value; OnPropertyChanged(); }
    }

    // ── Coleção bindada ───────────────────────────────────────────────────
    public ObservableCollection<ProgramSelectItem> ProgramItems { get; } = [];

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // ── Construtor ────────────────────────────────────────────────────────
    public ProgramSelectionPage(LoyaltyProgramsApiService loyaltyProgramsApi)
    {
        InitializeComponent();
        _loyaltyProgramsApi = loyaltyProgramsApi;
    }

    // ════════════════════════════════════════════════════════════════════════
    // PARÂMETROS DE NAVEGAÇÃO
    // ════════════════════════════════════════════════════════════════════════

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        // 1. Modo
        var modeKey = query.Keys.FirstOrDefault(k => k.Equals("mode", StringComparison.OrdinalIgnoreCase));
        if (modeKey != null)
        {
            var modeValue = query[modeKey];
            if (modeValue is ProgramSelectionMode enumMode)
                _mode = enumMode;
            else if (modeValue?.ToString() is string modeStr
                     && Enum.TryParse<ProgramSelectionMode>(modeStr, true, out var parsedMode))
                _mode = parsedMode;
        }

        // 2. ID pré-selecionado
        var idKey = query.Keys.FirstOrDefault(k => k.Equals("selectedProgramId", StringComparison.OrdinalIgnoreCase));
        if (idKey != null)
        {
            var idValue = query[idKey];
            if (idValue is int id)
                _preSelectedProgramId = id;
            else if (idValue?.ToString() is string idStr && int.TryParse(idStr, out int parsedId))
                _preSelectedProgramId = parsedId;
        }

        // 3. Textos conforme o modo
        switch (_mode)
        {
            case ProgramSelectionMode.Filter:
                HeaderEyebrow = "Filtrar histórico";
                HeaderTitle = "Qual programa você quer visualizar?";
                ContinueButtonText = "Aplicar filtro";
                break;

            case ProgramSelectionMode.Assign:
                HeaderEyebrow = "Selecionar programa";
                HeaderTitle = "De qual programa é essa transação?";
                ContinueButtonText = "Confirmar";
                break;

            default:
                HeaderEyebrow = "A gente precisa saber...";
                HeaderTitle = "Quais os seus principais sistemas de pontuação atualmente?";
                ContinueButtonText = "Continuar";
                break;
        }

        OtherOptionLabel = "Outro";
        IsHeaderVisible = true;

        BindingContext = null;
        BindingContext = this;
    }

    // ════════════════════════════════════════════════════════════════════════
    // CICLO DE VIDA
    // ════════════════════════════════════════════════════════════════════════

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadProgramsAsync();
    }

    // ════════════════════════════════════════════════════════════════════════
    // CARREGAMENTO DE PROGRAMAS VIA API
    // ════════════════════════════════════════════════════════════════════════

    private async Task LoadProgramsAsync()
    {
        IsLoading = true;
        ProgramItems.Clear();
        _selectionOrder.Clear();
        SetOtherSelected(false);

        try
        {
            ApiResponse<GetLoyaltyProgramsResponseDto> response =
                await _loyaltyProgramsApi.GetAllProgramsAsync(
                    new GetLoyaltyProgramsRequestDto
                    {
                        Page = 1,
                        Size = 100,
                        Filters = new LoyaltyProgramFiltersDto { LoyaltyProgramIsActive = true }
                    });

            if (response.IsSuccess && response.Data?.LoyaltyPrograms is { } programs)
            {
                _otherProgram = programs.FirstOrDefault(IsGenericOtherProgram);

                foreach (LoyaltyProgramDto program in programs)
                {
                    // The generic "Outro" program is the "Outro" option below, not a tile.
                    // Programs without a logo are listed with their name.
                    if (IsGenericOtherProgram(program))
                        continue;

                    ProgramItems.Add(new ProgramSelectItem
                    {
                        Program = program,
                        LogoUrl = AppConstants.ResolveStorageUrl(program.LoyaltyProgramLogoUrl)
                    });
                }

                ApplyPreSelection();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ProgramSelectionPage] LoadProgramsAsync erro: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void ApplyPreSelection()
    {
        if (_preSelectedProgramId.HasValue)
        {
            ProgramSelectItem? match = ProgramItems
                .FirstOrDefault(p => p.Program.LoyaltyProgramId == _preSelectedProgramId.Value);

            if (match != null)
            {
                match.IsSelected = true;
                _selectionOrder.Add(match);
            }
            else if (_otherProgram != null && _preSelectedProgramId.Value == _otherProgram.LoyaltyProgramId)
            {
                SetOtherSelected(true);
            }
        }
        else if (_mode == ProgramSelectionMode.Filter)
        {
            SetOtherSelected(true);
        }

        UpdateContinueButton();
    }

    // ════════════════════════════════════════════════════════════════════════
    // SELEÇÃO DE PROGRAMAS
    // ════════════════════════════════════════════════════════════════════════

    private async void OnProgramTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is not Border border) return;
        if (border.BindingContext is not ProgramSelectItem item) return;

        // Filter e Assign: seleção única
        int effectiveMax = (_mode == ProgramSelectionMode.Filter || _mode == ProgramSelectionMode.Assign)
            ? 1
            : AppConstants.MaxProgramSelection;

        if (!item.IsSelected)
        {
            // Filter/Assign are single choice; in onboarding "Outro" is a complement and stays.
            if (_isOtherSelected && _mode != ProgramSelectionMode.Onboarding) SetOtherSelected(false);

            while (_selectionOrder.Count >= effectiveMax)
            {
                ProgramSelectItem oldest = _selectionOrder[0];
                _selectionOrder.RemoveAt(0);
                oldest.IsSelected = false;
            }

            item.IsSelected = true;
            _selectionOrder.Add(item);

            await border.ScaleTo(0.92, 100, Easing.CubicOut);
            await border.ScaleTo(1.0, 150, Easing.SpringOut);
        }
        else
        {
            item.IsSelected = false;
            _selectionOrder.Remove(item);
        }

        UpdateContinueButton();
    }

    private void OnOtherTapped(object? sender, TappedEventArgs e)
    {
        if (_isOtherSelected)
            SetOtherSelected(false);
        else
        {
            // Single choice in Filter/Assign; in onboarding "Outro" complements the chosen programs.
            if (_mode != ProgramSelectionMode.Onboarding)
                ClearProgramSelections();

            SetOtherSelected(true);
        }

        UpdateContinueButton();
    }

    private void SetOtherSelected(bool selected)
    {
        _isOtherSelected = selected;
        OtherOptionBorder.Stroke = selected
            ? new SolidColorBrush(Color.FromArgb("#3A6B4A"))
            : new SolidColorBrush(Colors.Transparent);
    }

    private void ClearProgramSelections()
    {
        foreach (ProgramSelectItem item in ProgramItems)
            item.IsSelected = false;
        _selectionOrder.Clear();
    }

    private void UpdateContinueButton()
    {
        ContinueButton.IsEnabled = _mode switch
        {
            // "Todos" (nothing or "Outro" selected) is a valid filter.
            ProgramSelectionMode.Filter => true,
            // A transaction needs a program: a tile or the generic "Outro".
            ProgramSelectionMode.Assign => _selectionOrder.Count > 0 || (_isOtherSelected && _otherProgram != null),
            // Onboarding: at least one real program; "Outro" alone isn't enough.
            _ => _selectionOrder.Count > 0
        };
    }

    private static bool IsGenericOtherProgram(LoyaltyProgramDto program) =>
        program.LoyaltyProgramName.Equals("Outro", StringComparison.OrdinalIgnoreCase) ||
        program.LoyaltyProgramName.Equals("Outros", StringComparison.OrdinalIgnoreCase);

    // ════════════════════════════════════════════════════════════════════════
    // SALVAR / DEVOLVER E NAVEGAR
    // ════════════════════════════════════════════════════════════════════════

    private async void OnContinueClicked(object sender, EventArgs e)
    {
        ContinueButton.IsEnabled = false;

        switch (_mode)
        {
            case ProgramSelectionMode.Filter:
                await ApplyFilterSelectionAsync();
                return;

            case ProgramSelectionMode.Assign:
                await ApplyAssignSelectionAsync();
                return;
        }

        // ── Onboarding ──
        Guid? userId = AuthService.CurrentUserId;

        if (userId is null || _selectionOrder.Count == 0)
        {
            UpdateContinueButton();
            return;
        }

        var bulkRequest = new BulkUpdateUserLoyaltyProgramsRequestDto
        {
            Programs = _selectionOrder
                .Select((item, index) => new CreateUserLoyaltyProgramRequestDto
                {
                    LoyaltyProgramId = item.Program.LoyaltyProgramId,
                    DisplayOrder = (short)index
                })
                .ToList()
        };

        ApiResponse<GetUserLoyaltyProgramsResponseDto> result =
            await _loyaltyProgramsApi.BulkUpdateUserProgramsAsync(userId.Value, bulkRequest);

        if (!result.IsSuccess)
        {
            // ApiClient already showed the error; stay here so the user can try again
            // (going home without programs would just send them back to this page).
            UpdateContinueButton();
            return;
        }

        await Shell.Current.GoToAsync("//home");
    }

    /// <summary>
    /// Modo Filter: devolve o programa escolhido (ou "Todos") pro HistoryPage.
    /// </summary>
    private async Task ApplyFilterSelectionAsync()
    {
        ProgramSelectItem? selected = _selectionOrder.Count > 0 ? _selectionOrder[0] : null;

        var resultParams = new Dictionary<string, object>();

        if (selected is null || _isOtherSelected)
        {
            resultParams["selectedProgramId"] = null!;
            resultParams["selectedProgramName"] = "Todos";
            resultParams["selectedProgramLogoUrl"] = string.Empty; // <-- Corrigido aqui
            resultParams["selectedProgramPrimaryColor"] = string.Empty;
            resultParams["selectedProgramSecondaryColor"] = string.Empty;
        }
        else
        {
            resultParams["selectedProgramId"] = selected.Program.LoyaltyProgramId;
            resultParams["selectedProgramName"] = selected.Program.LoyaltyProgramName;
            resultParams["selectedProgramLogoUrl"] = selected.LogoUrl; // <-- Corrigido aqui
            resultParams["selectedProgramPrimaryColor"] = selected.Program.LoyaltyProgramBrandPrimaryColor ?? string.Empty;
            resultParams["selectedProgramSecondaryColor"] = selected.Program.LoyaltyProgramBrandSecondaryColor ?? string.Empty;
        }

        await Shell.Current.GoToAsync("..", resultParams);
    }
    /// <summary>
    /// Modo Assign: devolve o programa escolhido pro TransactionDetailPage.
    /// Usa as mesmas chaves de resultado do Filter para reaproveitar o
    /// IQueryAttributable já existente na TransactionDetailPage.
    /// </summary>
    private async Task ApplyAssignSelectionAsync()
    {
        ProgramSelectItem? selected = _selectionOrder.Count > 0 ? _selectionOrder[0] : null;

        // "Outro" assigns the catalogue's generic "Outro" program.
        LoyaltyProgramDto? program = _isOtherSelected ? _otherProgram : selected?.Program;

        if (program is null)
        {
            await Shell.Current.GoToAsync("..");
            return;
        }

        string logoUrl = selected != null && !_isOtherSelected
            ? selected.LogoUrl
            : AppConstants.ResolveStorageUrl(program.LoyaltyProgramLogoUrl);

        var resultParams = new Dictionary<string, object>
        {
            ["selectedProgramId"] = program.LoyaltyProgramId,
            ["selectedProgramName"] = program.LoyaltyProgramName,
            ["selectedProgramLogoUrl"] = logoUrl,
            ["selectedProgramPrimaryColor"] = program.LoyaltyProgramBrandPrimaryColor ?? string.Empty,
            ["selectedProgramSecondaryColor"] = program.LoyaltyProgramBrandSecondaryColor ?? string.Empty,
        };

        await Shell.Current.GoToAsync("..", resultParams);
    }
}

// ════════════════════════════════════════════════════════════════════════════
// VIEW MODEL
// ════════════════════════════════════════════════════════════════════════════

public sealed class ProgramSelectItem : INotifyPropertyChanged
{
    private bool _isSelected;

    public required LoyaltyProgramDto Program { get; init; }
    public required string LogoUrl { get; init; }

    public bool HasLogo => !string.IsNullOrWhiteSpace(LogoUrl);
    public bool ShowName => !HasLogo;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}