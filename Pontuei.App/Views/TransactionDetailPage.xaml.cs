using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using CommunityToolkit.Maui;
using CommunityToolkit.Maui.Alerts;
using CommunityToolkit.Maui.Core;
using CommunityToolkit.Maui.Extensions;
using CommunityToolkit.Maui.Views;
using Pontuei.App.Controls;
using Pontuei.App.Services;
using Pontuei.Shared.Dtos.Objects;
using Pontuei.Shared.Dtos.Requests;
using Pontuei.Shared.Dtos.Responses;
using Pontuei.Shared.Enums;

namespace Pontuei.App.Views;

public enum TransactionDetailMode { Create, View, Edit }

public partial class TransactionDetailPage : BasePage, IQueryAttributable, IUnsavedChangesGuard
{
    private CancellationTokenSource? _holdCts;
    private bool _isIncrementing;
    private readonly TransactionApiService _transactionApi; // <-- Injetado via MauiProgram

    private TransactionDetailMode _mode;
    private string _description = string.Empty;
    private string _store = string.Empty;
    private decimal _totalValue;
    private DateOnly _purchaseDate = DateOnly.FromDateTime(DateTime.Today);
    private DateOnly? _receiptDate = null; // FIX 1: null = user hasn't received items yet
    private int _deadlineDays = 30;
    private decimal _pointsPerReal = 1.0m;
    private bool _isInternalUpdate = false;
    private DateOnly _statusDate = DateOnly.FromDateTime(DateTime.Today);
    private LoyaltyProgramDto? _selectedProgram;
    private Guid? _transactionId;
    // Guardamos o ID aqui quando vem por query param, e carregamos em OnAppearing
    // onde podemos usar async/await com segurança (ApplyQueryAttributes é sync).
    private Guid? _pendingTransactionId;
    private decimal _estimatedPoints;
    private TransactionStatus _status = TransactionStatus.Pending;
    private DateOnly? _deadline;

    /// <summary>Last state read from the API: "Cancelar" in edit mode goes back to it.</summary>
    private TransactionDetailResponseDto? _loadedDto;
    /// <summary>Form state when edit mode started, to know whether anything changed.</summary>
    private string? _editSnapshot;
    /// <summary>Set right before the page closes itself (after saving/deleting): no discard prompt.</summary>
    private bool _isClosing;
    /// <summary>Media list last received from the media page, so a re-delivered parameter isn't applied twice.</summary>
    private List<MediaSlotModel>? _appliedMediaSlots;

    /// <summary>Edits that would be lost if the page closed now (checked by AppShell before leaving).</summary>
    public bool HasUnsavedChanges => !_isClosing && _mode switch
    {
        TransactionDetailMode.Create =>
            !string.IsNullOrWhiteSpace(Description)
            || !string.IsNullOrWhiteSpace(Store)
            || _totalValue > 0
            || _receiptDate.HasValue
            || _mediaSlots.Any(s => !s.IsDeleted),
        TransactionDetailMode.Edit => _editSnapshot != null && BuildSnapshot() != _editSnapshot,
        _ => false
    };

    private string BuildSnapshot() => string.Join("|",
        Description, Store, _totalValue, _purchaseDate, _receiptDate, _deadlineDays, _pointsPerReal,
        _selectedProgram?.LoyaltyProgramId,
        string.Join(",", _mediaSlots.Where(s => !s.IsDeleted).Select(s => s.OriginalMediaId?.ToString() ?? s.LocalPath)));

    /// <summary>Pending and Late transactions can still be edited and have their status updated.</summary>
    private bool IsOpen => _status is TransactionStatus.Pending or TransactionStatus.Late;
    // A lista que guarda o estado dos até 6 arquivos
    private List<MediaSlotModel> _mediaSlots = new();

    /// <summary>Closed transactions: last day the receipts are kept (API retention rule).</summary>
    private DateOnly? _mediaAvailableUntil;
    /// <summary>When the receipts were deleted by the retention rule.</summary>
    private DateTime? _mediaPurgedAt;

    /// <summary>Shown under the folder icon: how many files are attached (or how to add some).</summary>
    public string MediaSummaryText
    {
        get
        {
            int count = _mediaSlots.Count(s => !s.IsDeleted);

            if (count == 0 && _mediaPurgedAt is DateTime purgedAt)
                return $"Comprovantes apagados em {purgedAt.ToLocalTime():dd/MM/yyyy}";

            string files = count switch
            {
                0 => _mode == TransactionDetailMode.View ? "Nenhum comprovante" : "Adicionar comprovantes",
                1 => "1 arquivo",
                _ => $"{count} arquivos"
            };

            return count > 0 && _mediaAvailableUntil is DateOnly until
                ? $"{files} · disponíveis até {until:dd/MM/yyyy}"
                : files;
        }
    }

    /// <summary>Explains the retention period on the media page of a closed transaction.</summary>
    private string? MediaRetentionNote => _mediaPurgedAt is DateTime purgedAt
        ? $"Os comprovantes desta transação foram apagados em {purgedAt.ToLocalTime():dd/MM/yyyy}, ao fim do prazo de guarda."
        : _mediaAvailableUntil is DateOnly until
            ? $"Os comprovantes ficam disponíveis até {until:dd/MM/yyyy} e depois são apagados. Toque num arquivo para abri-lo e salvar uma cópia."
            : null;

    public string Description { get => _description; set { _description = value; OnPropertyChanged(); } }
    public string Store { get => _store; set { _store = value; OnPropertyChanged(); } }

    private long _cents = 0;
    private string _rawTotalValueInput = string.Empty;

    public string FormattedTotalValue
    {
        get
        {
            // If the user is currently typing, show what they typed
            if (!string.IsNullOrEmpty(_rawTotalValueInput))
                return _rawTotalValueInput;

            // Otherwise, show the formatted value
            return _totalValue == 0 ? string.Empty : _totalValue.ToString("C", CultureInfo.GetCultureInfo("pt-BR"));
        }
        set
        {
        }
    }

    // Add a new method to format the value when the user finishes editing
    private void OnTotalValueUnfocused(object sender, FocusEventArgs e)
    {
        _rawTotalValueInput = string.Empty; // Clear raw input
        OnPropertyChanged(nameof(FormattedTotalValue)); // Now format it!
    }

    public string FormattedPurchaseDate => _purchaseDate.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("pt-BR"));

    // View mode: left box = when the items arrived (or the purchase date, if they haven't yet);
    // right box = the date the points are expected (computed by the API, falls back to the purchase date).
    // Create/Edit mode: purchase date and item receipt date (both editable).
    public string FirstDateHeader => (_mode == TransactionDetailMode.View && _receiptDate.HasValue)
        ? "RECEBIMENTO DE ITENS"
        : "DATA DE COMPRA";

    public string FormattedFirstDate => (_mode == TransactionDetailMode.View && _receiptDate.HasValue)
        ? _receiptDate.Value.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("pt-BR"))
        : FormattedPurchaseDate;

    public string SecondDateHeader => _mode == TransactionDetailMode.View
        ? "DATA ESPERADA DE PONTUAÇÃO"
        : "RECEBIMENTO DE ITENS";

    public string FormattedSecondDate
    {
        get
        {
            if (_mode == TransactionDetailMode.View)
            {
                DateOnly deadline = _deadline ?? (_receiptDate ?? _purchaseDate).AddDays(_deadlineDays);
                return deadline.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("pt-BR"));
            }

            return _receiptDate?.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("pt-BR")) ?? "Não definido";
        }
    }

    private void NotifyDateDisplayChanged()
    {
        OnPropertyChanged(nameof(FirstDateHeader));
        OnPropertyChanged(nameof(FormattedFirstDate));
        OnPropertyChanged(nameof(SecondDateHeader));
        OnPropertyChanged(nameof(FormattedSecondDate));
        OnPropertyChanged(nameof(ReceiptDateTextColor));
        OnPropertyChanged(nameof(CanClearReceiptDate));
    }

    public Color ReceiptDateTextColor => Color.FromArgb(_receiptDate.HasValue ? "#1A1A1A" : "#BDBDBD");

    public string FormattedStatusDate => _statusDate.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("pt-BR"));
    public string DeadlineDaysDisplay => $"{_deadlineDays} dias";
    public string PointsPerRealDisplay => $"{_pointsPerReal:F1}pts";
    public bool IsReadOnly => _mode == TransactionDetailMode.View;
    public bool IsEditable => !IsReadOnly;

    // FIX 1: × clear button only visible in Create mode when a date was picked
    public bool CanClearReceiptDate => _receiptDate.HasValue && _mode == TransactionDetailMode.Create;

    public TransactionDetailPage(TransactionApiService transactionApi)
    {
        InitializeComponent();
        _transactionApi = transactionApi;
        BindingContext = this;
        // Inicializa o Entry de pontuação com o valor default (não vem de binding)
        PointsEntry.Text = _pointsPerReal.ToString("F1", CultureInfo.GetCultureInfo("pt-BR"));
        SetMode(TransactionDetailMode.Create);
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        // 1. Recebe a lista de volta da tela de Mídias
        // Shell may hand earlier parameters to this page again when returning to it, so each one
        // is applied only when it brings something new (a re-applied transactionId used to reload
        // the page in the middle of an edit, dropping the new media and the edits).
        if (query.TryGetValue("updatedMediaSlots", out var slotsObj) && slotsObj is List<MediaSlotModel> updatedSlots
            && !ReferenceEquals(updatedSlots, _appliedMediaSlots))
        {
            _appliedMediaSlots = updatedSlots;
            _mediaSlots = updatedSlots;
            OnPropertyChanged(nameof(MediaSummaryText));
        }

        // 2. Guarda o transactionId para carregar em OnAppearing (evita race condition:
        //    ApplyQueryAttributes é chamado antes da página estar pronta para async)
        if (query.TryGetValue("transactionId", out var idObj) && idObj != null)
        {
            if (Guid.TryParse(idObj.ToString(), out var id) && id != Guid.Empty
                && id != _transactionId && id != _pendingTransactionId)
            {
                _pendingTransactionId = id;
            }
        }

        // 3. Recebeu programa da FAB na Home
        //    Only the initial value of a new transaction: never over a program already chosen.
        if (query.TryGetValue("SelectedProgram", out var progObj) && progObj is LoyaltyProgramDto dto
            && _mode == TransactionDetailMode.Create && _selectedProgram == null)
        {
            _selectedProgram = dto;
            UpdateProgramPill();
        }

        // 4. Recebeu programa do Seletor
        if (query.TryGetValue("selectedProgramId", out var pIdObj) && pIdObj != null)
        {
            if (int.TryParse(pIdObj.ToString(), out int pId))
            {
                string pName = query.TryGetValue("selectedProgramName", out var name) ? name?.ToString() ?? "Desconhecido" : "Desconhecido";

                // Always build a fresh instance instead of mutating _selectedProgram in place:
                // it may still be the very same LoyaltyProgramDto reference shared with the
                // Home dashboard's card/nav-bar state (see branch 3 above), and editing it here
                // would corrupt that other screen's data.
                LoyaltyProgramDto newProgram = new LoyaltyProgramDto
                {
                    LoyaltyProgramId = pId,
                    LoyaltyProgramName = pName,
                    LoyaltyProgramBrandPrimaryColor = query.TryGetValue("selectedProgramPrimaryColor", out var pColor) ? pColor?.ToString() ?? "" : _selectedProgram?.LoyaltyProgramBrandPrimaryColor,
                    LoyaltyProgramBrandSecondaryColor = query.TryGetValue("selectedProgramSecondaryColor", out var sColor) ? sColor?.ToString() ?? "" : _selectedProgram?.LoyaltyProgramBrandSecondaryColor,
                    // FIX 4: carry the logo URL from the selector so UpdateProgramPill can show it
                    LoyaltyProgramLogoUrl = query.TryGetValue("selectedProgramLogoUrl", out var logoUrl) ? logoUrl?.ToString() : _selectedProgram?.LoyaltyProgramLogoUrl,
                };

                _selectedProgram = newProgram;

                UpdateProgramPill();
                ClearFieldError(ProgramSelectorBorder, ProgramError);
            }
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        BottomNav.SetActiveTab(Controls.BottomNavBar.NavTab.Details);

        // Carrega a transação da API aqui, onde async/await funciona corretamente.
        // ApplyQueryAttributes (sync) apenas guardou o ID em _pendingTransactionId.
        if (_pendingTransactionId.HasValue)
        {
            var id = _pendingTransactionId.Value;
            _pendingTransactionId = null; // limpa para não recarregar em OnAppearing futuro
            await LoadTransactionFromApiAsync(id);
        }
    }

    private async Task LoadTransactionFromApiAsync(Guid id)
    {
        var userId = AuthService.CurrentUserId;
        if (userId == null) return;

        // BATE NA API REAL PARA CARREGAR A TRANSAÇÃO!
        var response = await _transactionApi.GetTransactionByIdAsync(userId.Value, id);
        if (response.IsSuccess && response.Data != null)
        {
            LoadFromDto(response.Data);
            SetMode(TransactionDetailMode.View);
        }
        else
        {
            // ApiClient already showed the error; there's nothing to display here.
            _isClosing = true;
            await Shell.Current.GoToAsync("..");
        }
    }

    private void SetMode(TransactionDetailMode mode)
    {
        _mode = mode;
        bool isView = mode == TransactionDetailMode.View;
        bool isCreateOrEdit = mode is TransactionDetailMode.Create or TransactionDetailMode.Edit;

        PageTitleLabel.Text = mode switch
        {
            TransactionDetailMode.Create => "Criar nova transação",
            TransactionDetailMode.View => "Detalhes de transação",
            TransactionDetailMode.Edit => "Editar transação",
            _ => string.Empty
        };

        DeleteButton.IsVisible = isView;
        // Received/Disputed are final: the API only edits or re-status open transactions.
        EditButton.IsVisible = isView && IsOpen;

        DeadlineStepperGrid.InputTransparent = isView;
        PointsStepperGrid.InputTransparent = isView;

        UpdateStatusButton.IsVisible = isView && IsOpen;
        UpdateStatusPanel.IsVisible = false;

        // While creating/editing, the bottom bar becomes Cancelar/Salvar, always on screen: the
        // nav bar's home button looked like "done" and dropped the form, and Salvar was below the fold.
        SaveCancelButtons.IsVisible = isCreateOrEdit;
        BottomNav.IsVisible = isView;
        _editSnapshot = mode == TransactionDetailMode.Edit ? BuildSnapshot() : null;

        OnPropertyChanged(nameof(IsReadOnly));
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(MediaSummaryText));
        OnPropertyChanged(nameof(CanClearReceiptDate)); // FIX 1: re-evaluate when mode changes
        NotifyDateDisplayChanged();

        // FIX 2: update the action button label whenever View mode is entered
        if (isView)
            RefreshUpdateStatusButtonLabel();
    }

    private void LoadFromDto(TransactionDetailResponseDto dto)
    {
        _loadedDto = dto;
        _transactionId = dto.TransactionId;
        Description = dto.TransactionDescription;
        Store = dto.TransactionStore;
        _purchaseDate = dto.TransactionPurchaseDate;
        // FIX 1: preserve null — don't fall back to purchase date
        _receiptDate = dto.TransactionItemReceiptDate;
        _deadlineDays = dto.TransactionReceiptDeadlineDays;
        _pointsPerReal = dto.TransactionPointsPerReal;
        _selectedProgram = dto.LoyaltyProgram;
        _status = dto.TransactionStatus;
        _deadline = dto.Deadline;
        _totalValue = dto.TransactionTotalValue;
        _cents = (long)(_totalValue * 100);
        _mediaAvailableUntil = dto.MediaAvailableUntil;
        _mediaPurgedAt = dto.MediaPurgedAt;

        _isInternalUpdate = true;
        PointsEntry.Text = _pointsPerReal.ToString("F1", CultureInfo.GetCultureInfo("pt-BR"));
        _isInternalUpdate = false;
        _estimatedPoints = dto.TransactionEstimatedPoints;

        // FIX 3: TotalValueEntry has no Text binding — populate it directly on the UI thread
        Application.Current?.Dispatcher.Dispatch(() =>
        {
            TotalValueEntry.TextChanged -= OnTotalValueTextChanged;
            TotalValueEntry.Text = _totalValue == 0
                ? string.Empty
                : _totalValue.ToString("C", CultureInfo.GetCultureInfo("pt-BR"));
            TotalValueEntry.TextChanged += OnTotalValueTextChanged;
        });

        // Limpa e popula as mídias até o limite de 6, respeitando a ordem de exibição
        _mediaSlots = dto.Medias
            .OrderBy(m => m.TransactionMediaDisplayOrder)
            .Take(6)
            .Select(m => new MediaSlotModel
            {
                OriginalMediaId = m.TransactionMediaId,
                RemoteUrl = m.TransactionMediaFileUrl,
                FileType = m.TransactionMediaFileType,
                FileName = Path.GetFileName(m.TransactionMediaFileUrl ?? string.Empty)
            })
            .ToList();
        _appliedMediaSlots = null;
        OnPropertyChanged(nameof(MediaSummaryText));

        OnPropertyChanged(nameof(FormattedPurchaseDate));
        NotifyDateDisplayChanged();
        OnPropertyChanged(nameof(ReceiptDateTextColor));  // FIX 1
        OnPropertyChanged(nameof(CanClearReceiptDate));   // FIX 1
        OnPropertyChanged(nameof(DeadlineDaysDisplay));
        OnPropertyChanged(nameof(PointsPerRealDisplay));
        UpdateProgramPill();
        RefreshUpdateStatusButtonLabel(); // FIX 2: label may depend on whether receipt date exists
    }

    // FIX 2: keeps the action button label in sync with whether items have been received
    private void RefreshUpdateStatusButtonLabel()
    {
        UpdateStatusButtonLabel.Text = _receiptDate.HasValue
            ? "Atualizar status"
            : "Confirmar recebimento de itens";
    }

    // ── Hold-to-repeat para Pontuação ──────────────────────────────────────
    // Cancela qualquer hold anterior e inicia um novo ciclo de repetição.
    // Chamado tanto por OnPointsMinus quanto OnPointsPlus antes de aplicar o step.
    private void StartHoldRepeat(bool incrementing)
    {
        _holdCts?.Cancel();
        _holdCts?.Dispose();
        _holdCts = new CancellationTokenSource();
        _isIncrementing = incrementing;
        _ = HoldRepeatLoopAsync(_holdCts.Token);
    }

    private async Task HoldRepeatLoopAsync(CancellationToken ct)
    {
        // Espera inicial antes de começar a repetir (sensação de "segurar")
        await Task.Delay(400, ct).ConfigureAwait(false);

        while (!ct.IsCancellationRequested)
        {
            MainThread.BeginInvokeOnMainThread(UpdatePoints);
            await Task.Delay(120, ct).ConfigureAwait(false);
        }
    }

    // Chamado quando o usuário levanta o dedo (ou o foco sai) — cancela o hold.
    private void StopHoldRepeat()
    {
        _holdCts?.Cancel();
        _holdCts?.Dispose();
        _holdCts = null;
    }

    private void UpdatePoints()
    {
        decimal step = 0.1m;
        if (_isIncrementing && _pointsPerReal < TransactionLimits.MaxPointsPerReal) _pointsPerReal = Math.Round(_pointsPerReal + step, 1);
        else if (_pointsPerReal > 0.1m) _pointsPerReal = Math.Round(_pointsPerReal - step, 1);

        PointsEntry.TextChanged -= OnPointsTextChanged;
        PointsEntry.Text = _pointsPerReal.ToString("F1", CultureInfo.GetCultureInfo("pt-BR"));
        PointsEntry.TextChanged += OnPointsTextChanged;
    }

    private void OnPointsUnfocused(object sender, FocusEventArgs e)
    {
        // Ao sair do campo, força o formato correto (F1)
        if (decimal.TryParse(PointsEntry.Text.Replace(".", ","),
                NumberStyles.Number,
                CultureInfo.GetCultureInfo("pt-BR"),
                out decimal val))
        {
            _pointsPerReal = val;
        }
        PointsEntry.TextChanged -= OnPointsTextChanged;
        PointsEntry.Text = _pointsPerReal.ToString("F1", CultureInfo.GetCultureInfo("pt-BR"));
        PointsEntry.TextChanged += OnPointsTextChanged;
    }

    private void UpdateProgramPill()
    {
        if (_selectedProgram == null) return;

        string? resolvedLogoUrl = AppConstants.ResolveStorageUrl(_selectedProgram.LoyaltyProgramLogoUrl);

        bool hasLogo = !string.IsNullOrWhiteSpace(resolvedLogoUrl)
            && Uri.TryCreate(resolvedLogoUrl, UriKind.Absolute, out _);

        ProgramLogoBorder.IsVisible = hasLogo;
        ProgramNameLabel.IsVisible = !hasLogo;

        if (hasLogo)
            ProgramLogoImage.Source = ImageSource.FromUri(new Uri(resolvedLogoUrl!));
        else
            ProgramNameLabel.Text = _selectedProgram.LoyaltyProgramName;

        var primary = ParseColor(_selectedProgram.LoyaltyProgramBrandPrimaryColor, "#E4002B");
        var secondary = ParseColor(_selectedProgram.LoyaltyProgramBrandSecondaryColor, "#B8001F");

        ProgramGradientStart.Color = primary;
        ProgramGradientMid.Color = secondary;
        ProgramGradientEnd.Color = primary;
    }

    private static Color ParseColor(string? hex, string fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return Color.FromArgb(fallback);
        try { return Color.FromArgb(hex.StartsWith('#') ? hex : $"#{hex}"); }
        catch { return Color.FromArgb(fallback); }
    }

    // ── Handlers Steppers ──────────────────────────────────────────────────
    private void OnDeadlineMinus(object sender, TappedEventArgs e) { if (_deadlineDays > 1) { _deadlineDays--; OnPropertyChanged(nameof(DeadlineDaysDisplay)); } }
    private void OnDeadlinePlus(object sender, TappedEventArgs e) { if (_deadlineDays < TransactionLimits.MaxDeadlineDays) { _deadlineDays++; OnPropertyChanged(nameof(DeadlineDaysDisplay)); } }
    // Pressed dispara no momento exato que o dedo toca — ideal para hold-to-repeat.
    // O step imediato acontece aqui; o loop de repetição começa após 400ms de hold.
    private void OnPointsMinusPressed(object sender, EventArgs e)
    {
        if (_pointsPerReal > 0.1m)
        {
            _pointsPerReal = Math.Round(_pointsPerReal - 0.1m, 1);
            UpdatePointsEntry();
        }
        StartHoldRepeat(incrementing: false);
    }

    private void OnPointsPlusPressed(object sender, EventArgs e)
    {
        if (_pointsPerReal < TransactionLimits.MaxPointsPerReal)
            _pointsPerReal = Math.Round(_pointsPerReal + 0.1m, 1);
        UpdatePointsEntry();
        StartHoldRepeat(incrementing: true);
    }

    // Released dispara quando o dedo levanta — cancela o loop de repetição.
    private void OnPointsStepperReleased(object sender, EventArgs e) => StopHoldRepeat();

    // Método auxiliar para atualizar o texto com segurança.
    // Desinscreve o evento antes de mudar o texto para evitar que o Android
    // dispare TextChanged de forma assíncrona depois que _isInternalUpdate já virou false.
    private void UpdatePointsEntry()
    {
        PointsEntry.TextChanged -= OnPointsTextChanged;
        PointsEntry.Text = _pointsPerReal.ToString("F1", CultureInfo.GetCultureInfo("pt-BR"));
        PointsEntry.TextChanged += OnPointsTextChanged;
    }

    // ── Pickers de Data com CalendarPopup ──────────────────────────────────
    private async void OnPickPurchaseDateTapped(object sender, TappedEventArgs e)
    {
        if (_mode == TransactionDetailMode.View) return;
        if (await PickDateAsync(_purchaseDate) is DateOnly picked)
        {
            _purchaseDate = picked;
            // The box is bound to FormattedFirstDate: notifying only FormattedPurchaseDate left the
            // old date on screen until another date refreshed the display.
            OnPropertyChanged(nameof(FormattedPurchaseDate));
            NotifyDateDisplayChanged();
        }
    }

    private async void OnPickReceiptDateTapped(object sender, TappedEventArgs e)
    {
        if (_mode == TransactionDetailMode.View) return;
        // FIX 1: fall back to today when no date is set yet
        DateOnly startDate = _receiptDate ?? DateOnly.FromDateTime(DateTime.Today);
        if (await PickDateAsync(startDate) is DateOnly picked)
        {
            _receiptDate = picked;
            NotifyDateDisplayChanged();
            OnPropertyChanged(nameof(ReceiptDateTextColor));
            OnPropertyChanged(nameof(CanClearReceiptDate));
        }
    }

    // FIX 1: clears the receipt date back to null (only available in Create mode)
    private void OnClearReceiptDateTapped(object sender, TappedEventArgs e)
    {
        _receiptDate = null;
        NotifyDateDisplayChanged();
        OnPropertyChanged(nameof(ReceiptDateTextColor));
        OnPropertyChanged(nameof(CanClearReceiptDate));
    }

    private async void OnPickStatusDateTapped(object sender, TappedEventArgs e)
    {
        if (await PickDateAsync(_statusDate) is DateOnly picked)
        {
            _statusDate = picked;
            OnPropertyChanged(nameof(FormattedStatusDate));
        }
    }

    private async Task<DateOnly?> PickDateAsync(DateOnly current)
    {
        var popup = new CalendarPopup(current);
        // No toolkit frame/shadow around it: the calendar draws its own rounded card.
        var popupResult = await this.ShowPopupAsync<object>(popup, new PopupOptions { Shape = null, Shadow = null });
        if (popupResult?.Result is DateOnly pickedDate) return pickedDate;
        return null;
    }

    private void OnTotalValueTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender is not Entry entry) return;

        // Desliga o evento para evitar recursão
        entry.TextChanged -= OnTotalValueTextChanged;

        ClearFieldError(TotalValueBorder, TotalValueError);

        try
        {
            string newText = e.NewTextValue ?? "";

            // Remove tudo que não for dígito
            string digitsOnly = new string(newText.Where(char.IsDigit).ToArray());

            // Se o usuário apagou tudo
            if (string.IsNullOrEmpty(digitsOnly))
            {
                _cents = 0;
                _totalValue = 0;
                entry.Text = string.Empty;
            }
            else
            {
                // Se o usuário digitou algo, converte para Long para tratar como centavos
                if (long.TryParse(digitsOnly, out long parsedValue))
                {
                    // Se a string ficou maior (digitação) ou menor (apagando)
                    // Se o usuário digitou um número, nós atualizamos o valor em centavos
                    // A lógica abaixo trata o fluxo de digitação "da direita para a esquerda"
                    if (digitsOnly.Length > 0)
                    {
                        _cents = parsedValue;
                        _totalValue = _cents / 100m;
                    }
                }

                // Formata o valor atual como moeda (R$ 1.234,56)
                string formatted = _totalValue.ToString("C", CultureInfo.GetCultureInfo("pt-BR"));

                // Dispatch para evitar o erro de Android (Spannable)
                Application.Current?.Dispatcher.Dispatch(() =>
                {
                    entry.Text = formatted;
                    entry.CursorPosition = formatted.Length;
                });
            }
        }
        finally
        {
            // Religamos o evento
            entry.TextChanged += OnTotalValueTextChanged;
        }
    }

    private async void OnChangeProgramTapped(object sender, TappedEventArgs e)
    {
        if (_mode == TransactionDetailMode.View) return;

        var navParams = new ShellNavigationQueryParameters { { "mode", ProgramSelectionMode.Assign } };
        if (_selectedProgram != null) navParams.Add("selectedProgramId", _selectedProgram.LoyaltyProgramId);

        await Shell.Current.GoToAsync("program-selection", navParams);
    }

    private async void OnMediaTapped(object sender, TappedEventArgs e)
    {
        // Envia a lista pro usuário gerenciar (até 6 fotos/pdfs)
        // Single-use parameters: Shell must not hand them to the page again later.
        var navParams = new ShellNavigationQueryParameters
        {
            { "isReadOnly", _mode == TransactionDetailMode.View },
            { "mediaSlots", _mediaSlots }
        };
        if (MediaRetentionNote is string note) navParams.Add("retentionNote", note);
        await Shell.Current.GoToAsync("transaction-media", navParams);
    }

    private async void OnDeleteTapped(object sender, TappedEventArgs e)
    {
        bool confirm = await DisplayAlertAsync("Excluir", "Tem certeza que deseja excluir esta transação?", "Excluir", "Cancelar");
        if (!confirm) return;

        var userId = AuthService.CurrentUserId;
        if (!userId.HasValue || !_transactionId.HasValue) return;

        var result = await _transactionApi.DeleteTransactionAsync(userId.Value, _transactionId.Value);
        if (!result.IsSuccess) return; // ApiClient already showed the error; stay on the page

        DataChangeTracker.MarkChanged();
        _isClosing = true;
        await Toast.Make("Transação excluída.", ToastDuration.Short).Show();
        await Shell.Current.GoToAsync("..");
    }

    private void OnEditTapped(object sender, TappedEventArgs e)
    {
        UpdateStatusPanel.IsVisible = false;
        SetMode(TransactionDetailMode.Edit);
    }

    private async void OnUpdateStatusTapped(object sender, TappedEventArgs e)
    {
        // Se ainda não tem data de recebimento, força a escolha primeiro
        if (!_receiptDate.HasValue)
        {
            bool success = await OnConfirmItemReceiptAsync();
            if (!success) return;
        }

        // Preenche o campo com os pontos esperados por padrão
        ActualPointsEntry.Text = Math.Round(_estimatedPoints).ToString("0", CultureInfo.InvariantCulture);

        UpdateStatusPanel.IsVisible = true;
        UpdateStatusButton.IsVisible = false;
    }

    // FIX 2: sets the item receipt date via the edit endpoint, then switches the button to "Atualizar status"
    private async Task<bool> OnConfirmItemReceiptAsync()
    {
        DateOnly? picked = await PickDateAsync(DateOnly.FromDateTime(DateTime.Today));
        if (picked == null) return false;

        var userId = AuthService.CurrentUserId;
        if (userId == null || !_transactionId.HasValue) return false;

        var req = new UpdateTransactionRequestDto { TransactionItemReceiptDate = picked };
        var res = await _transactionApi.UpdateTransactionAsync(userId.Value, _transactionId.Value, req);

        if (!res.IsSuccess) return false; // ApiClient already showed the error

        DataChangeTracker.MarkChanged();
        _receiptDate = picked;
        _deadline = res.Data?.Deadline ?? _deadline;
        if (res.Data != null) _loadedDto = res.Data;
        NotifyDateDisplayChanged();
        OnPropertyChanged(nameof(ReceiptDateTextColor));
        OnPropertyChanged(nameof(CanClearReceiptDate));
        RefreshUpdateStatusButtonLabel();

        return true;
    }

    private async void OnContestedTapped(object sender, TappedEventArgs e)
    {
        var userId = AuthService.CurrentUserId;
        if (userId == null || !_transactionId.HasValue) return;

        // Final status: the transaction can't be edited or re-opened afterwards.
        bool confirm = await DisplayAlertAsync("Marcar como contestada?",
            "Use quando os pontos não caíram e você abriu uma reclamação com o programa. A transação sai da tela inicial e não poderá mais ser editada. Os comprovantes ficam guardados por 180 dias e depois são apagados.",
            "Marcar", "Cancelar");
        if (!confirm) return;

        var req = new UpdateTransactionStatusRequestDto
        {
            TransactionStatus = TransactionStatus.Disputed,
            TransactionStatusEffectiveDate = _statusDate
        };

        var res = await _transactionApi.UpdateTransactionStatusAsync(userId.Value, _transactionId.Value, req);

        // On error ApiClient already showed the message: keep the panel open to try again.
        if (!res.IsSuccess) return;

        DataChangeTracker.MarkChanged();
        _isClosing = true;
        await Toast.Make("Transação marcada como contestada.", ToastDuration.Short).Show();
        await Shell.Current.GoToAsync("..");
    }

    private async void OnReceivedTapped(object sender, TappedEventArgs e)
    {
        var userId = AuthService.CurrentUserId;
        if (userId == null || !_transactionId.HasValue) return;

        // Captura os pontos editados (limpando qualquer formatação estranha que quebre o Parse)
        decimal? actualPoints = null;
        if (!string.IsNullOrWhiteSpace(ActualPointsEntry.Text))
        {
            // Troca vírgulas por pontos ou vice-versa de forma segura para decimais
            if (decimal.TryParse(ActualPointsEntry.Text.Replace(".", ","),
                    NumberStyles.Any,
                    CultureInfo.GetCultureInfo("pt-BR"),
                    out decimal parsed))
            {
                actualPoints = parsed;
            }
        }

        var req = new UpdateTransactionStatusRequestDto
        {
            TransactionStatus = TransactionStatus.Received,
            TransactionStatusEffectiveDate = _statusDate,
            TransactionActualReceivedPoints = actualPoints
        };

        var res = await _transactionApi.UpdateTransactionStatusAsync(userId.Value, _transactionId.Value, req);

        // On error ApiClient already showed the message: keep the panel open to try again.
        if (!res.IsSuccess) return;

        DataChangeTracker.MarkChanged();
        _isClosing = true;
        await Toast.Make("Pontos recebidos com sucesso!", ToastDuration.Short).Show();
        await Shell.Current.GoToAsync("..");
    }

    private void OnCancelStatusUpdateTapped(object sender, TappedEventArgs e)
    {
        UpdateStatusPanel.IsVisible = false;
        UpdateStatusButton.IsVisible = true;
    }

    private async void OnCancelTapped(object sender, TappedEventArgs e)
    {
        if (_isSaving) return;

        if (_mode == TransactionDetailMode.Edit)
        {
            if (HasUnsavedChanges && !await ConfirmDiscardAsync()) return;

            // Put back what was loaded: the fields kept the unsaved edits before.
            ClearAllErrors();
            if (_loadedDto != null) LoadFromDto(_loadedDto);
            SetMode(TransactionDetailMode.View);
            return;
        }

        // Create: AppShell asks before discarding a filled-in form.
        await Shell.Current.GoToAsync("..");
    }

    private Task<bool> ConfirmDiscardAsync() => DisplayAlertAsync(
        "Descartar alterações?",
        "As alterações feitas nesta transação não serão salvas.",
        "Descartar", "Continuar editando");

    private void OnPointsTextChanged(object? sender, TextChangedEventArgs e)
    {
        // Se a mudança foi feita pelo código (botão +/-), ignora
        if (_isInternalUpdate) return;

        if (sender is not Entry) return;

        string text = e.NewTextValue?.Replace(".", ",") ?? "";

        // Sempre parseia com pt-BR para que "1,0" → 1.0 e nunca 10
        if (decimal.TryParse(text,
                NumberStyles.Number,
                CultureInfo.GetCultureInfo("pt-BR"),
                out decimal parsed))
        {
            _pointsPerReal = parsed;
        }
    }

    private bool _isSaving;

    private void SetSaving(bool saving)
    {
        _isSaving = saving;
        SaveButtonLabel.Text = saving ? "Salvando..." : "Salvar";
        SaveButtonBorder.Opacity = saving ? 0.6 : 1;
        CancelButtonBorder.Opacity = saving ? 0.6 : 1;
    }

    private async void OnSaveTapped(object sender, TappedEventArgs e)
    {
        if (_isSaving) return;
        if (!Validate()) return;
        var userId = AuthService.CurrentUserId;
        if (userId == null) return;

        bool isCreate = _mode == TransactionDetailMode.Create;
        SetSaving(true);

        try
        {
            Guid currentTxId;

            // 1. Transaction fields. On error ApiClient already showed the message: stay on the form.
            if (isCreate)
            {
                var req = new CreateTransactionRequestDto
                {
                    TransactionDescription = Description.Trim(),
                    TransactionStore = Store.Trim(),
                    TransactionTotalValue = _totalValue,
                    TransactionPurchaseDate = _purchaseDate,
                    TransactionItemReceiptDate = _receiptDate, // null when not yet received
                    TransactionReceiptDeadlineDays = (short)_deadlineDays,
                    TransactionPointsPerReal = _pointsPerReal,
                    LoyaltyProgramId = _selectedProgram!.LoyaltyProgramId
                };

                var res = await _transactionApi.CreateTransactionAsync(userId.Value, req);
                if (!res.IsSuccess || res.Data == null) return;

                currentTxId = res.Data.TransactionId;
                _transactionId = currentTxId;
            }
            else if (_mode == TransactionDetailMode.Edit)
            {
                currentTxId = _transactionId!.Value;
                var req = new UpdateTransactionRequestDto
                {
                    TransactionDescription = Description.Trim(),
                    TransactionStore = Store.Trim(),
                    TransactionTotalValue = _totalValue,
                    TransactionPurchaseDate = _purchaseDate,
                    TransactionItemReceiptDate = _receiptDate,
                    TransactionReceiptDeadlineDays = (short)_deadlineDays,
                    TransactionPointsPerReal = _pointsPerReal,
                    LoyaltyProgramId = _selectedProgram!.LoyaltyProgramId
                };

                var res = await _transactionApi.UpdateTransactionAsync(userId.Value, currentTxId, req);
                if (!res.IsSuccess) return;
            }
            else return;

            DataChangeTracker.MarkChanged();

            // 2. Media (only when something was added or removed).
            bool mediaSaved = await SyncMediaAsync(userId.Value, currentTxId);

            if (isCreate)
            {
                // The transaction exists now: saving again would create a duplicate, so leave the form.
                _isClosing = true;
                await Toast.Make(mediaSaved
                        ? "Transação criada."
                        : "Transação criada, mas os comprovantes não foram enviados. Abra a transação para tentar de novo.",
                    mediaSaved ? ToastDuration.Short : ToastDuration.Long, 14).Show();
                await Shell.Current.GoToAsync("..");
            }
            else
            {
                // Edit: stay on the transaction, showing what the API saved.
                await Toast.Make(mediaSaved
                        ? "Alterações salvas."
                        : "Alterações salvas, mas os comprovantes não foram atualizados. Tente de novo.",
                    mediaSaved ? ToastDuration.Short : ToastDuration.Long, 14).Show();
                await LoadTransactionFromApiAsync(currentTxId);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TransactionDetailPage] OnSaveTapped error: {ex}");
            await Toast.Make("Ocorreu um erro ao salvar a transação. Tente novamente.", ToastDuration.Long, 14).Show();
        }
        finally
        {
            SetSaving(false);
        }
    }

    /// <summary>
    /// Sends the media changes (kept ids + new files) in one request. True when there was nothing
    /// to send or the API accepted it.
    /// </summary>
    private async Task<bool> SyncMediaAsync(Guid userId, Guid transactionId)
    {
        bool hasMediaChanges = _mediaSlots.Any(s => s.IsDeleted || !string.IsNullOrEmpty(s.LocalPath));
        if (!hasMediaChanges) return true;

        var streams = new List<Stream>();
        try
        {
            var filesToUpload = new List<(Stream stream, string fileName, string contentType)>();
            foreach (var slot in _mediaSlots.Where(s => !s.IsDeleted && !string.IsNullOrEmpty(s.LocalPath)))
            {
                if (!File.Exists(slot.LocalPath!)) continue;

                var stream = File.OpenRead(slot.LocalPath!);
                streams.Add(stream);

                // The API detects the real type from the content; this is only the declared type.
                string ext = Path.GetExtension(slot.LocalPath)!.ToLowerInvariant();
                string mime = ext switch
                {
                    ".pdf" => "application/pdf",
                    ".png" => "image/png",
                    ".webp" => "image/webp",
                    _ => "image/jpeg"
                };

                filesToUpload.Add((stream, Path.GetFileName(slot.LocalPath!), mime));
            }

            // Existing media the user kept, in display order. The API removes any other existing media.
            var keepMediaIds = _mediaSlots
                .Where(s => !s.IsDeleted && string.IsNullOrEmpty(s.LocalPath) && s.OriginalMediaId.HasValue)
                .Select(s => s.OriginalMediaId!.Value)
                .ToList();

            var mediaRes = await _transactionApi.BulkReplaceMediaAsync(userId, transactionId, keepMediaIds, filesToUpload);
            return mediaRes.IsSuccess;
        }
        finally
        {
            foreach (var s in streams) s.Dispose();

            // The resized copies made on picking aren't needed anymore: after this the page either
            // closes (create) or reloads from the API (edit).
            foreach (var slot in _mediaSlots.Where(s => !string.IsNullOrEmpty(s.LocalPath)))
                UploadImagePreparer.DeletePrepared(slot.LocalPath);
        }
    }

    private bool Validate()
    {
        bool isValid = true;
        ClearAllErrors();

        if (string.IsNullOrWhiteSpace(Description))
        {
            ShowFieldError(DescriptionBorder, DescriptionError, "Preencha a descrição.");
            isValid = false;
        }

        if (string.IsNullOrWhiteSpace(Store))
        {
            ShowFieldError(StoreBorder, StoreError, "Preencha o lugar de compra.");
            isValid = false;
        }

        if (_totalValue <= 0)
        {
            ShowFieldError(TotalValueBorder, TotalValueError, "Valor total deve ser maior que zero.");
            isValid = false;
        }

        if (_selectedProgram == null)
        {
            ShowFieldError(ProgramSelectorBorder, ProgramError, "Selecione um programa.");
            isValid = false;
        }

        if (_receiptDate.HasValue && _receiptDate.Value < _purchaseDate)
        {
            _ = Toast.Make("A data de recebimento dos itens não pode ser anterior à data da compra.", ToastDuration.Long, 14).Show();
            isValid = false;
        }

        if (_pointsPerReal <= 0 || _pointsPerReal > TransactionLimits.MaxPointsPerReal)
        {
            _ = Toast.Make($"A pontuação por real deve ficar entre 0,1 e {TransactionLimits.MaxPointsPerReal:N0}.", ToastDuration.Long, 14).Show();
            isValid = false;
        }

        if (_totalValue > TransactionLimits.MaxAmount)
        {
            ShowFieldError(TotalValueBorder, TotalValueError, "Valor acima do permitido.");
            isValid = false;
        }

        // The form is long: bring the first field with an error into view.
        VisualElement? firstError = new VisualElement?[] { DescriptionBorder, StoreBorder, TotalValueBorder }
            .FirstOrDefault(b => b is Border { StrokeThickness: > 0 });
        if (firstError != null)
            _ = MainScroll.ScrollToAsync(firstError, ScrollToPosition.Center, true);

        return isValid;
    }

    private static void ShowFieldError(Border? fieldBorder, Label? errorLabel, string message)
    {
        if (fieldBorder is not null)
        {
            fieldBorder.Stroke = Color.FromArgb("#E53935");
            fieldBorder.StrokeThickness = 1.5;
        }

        if (errorLabel is not null)
        {
            errorLabel.Text = message;
            errorLabel.IsVisible = true;
        }
    }

    private static void ClearFieldError(Border? fieldBorder, Label? errorLabel)
    {
        if (fieldBorder is not null)
        {
            fieldBorder.Stroke = Colors.Transparent;
            fieldBorder.StrokeThickness = 0;
        }

        if (errorLabel is not null)
            errorLabel.IsVisible = false;
    }

    private void ClearAllErrors()
    {
        ClearFieldError(DescriptionBorder, DescriptionError);
        ClearFieldError(StoreBorder, StoreError);
        ClearFieldError(TotalValueBorder, TotalValueError);
        ClearFieldError(ProgramSelectorBorder, ProgramError);
    }

    private void OnFieldTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender == DescriptionEntry)
            ClearFieldError(DescriptionBorder, DescriptionError);
        else if (sender == StoreEntry)
            ClearFieldError(StoreBorder, StoreError);
    }
}