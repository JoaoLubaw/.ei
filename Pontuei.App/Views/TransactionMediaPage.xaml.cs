using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using CommunityToolkit.Maui.Alerts;
using CommunityToolkit.Maui.Core;
using System.IO;

using Pontuei.Shared.Enums;
using Pontuei.App.Services.Api;
using Pontuei.App.Services;

namespace Pontuei.App.Views;

public partial class TransactionMediaPage : BasePage, IQueryAttributable
{
    private const long MaxFileSizeBytes = 10 * 1024 * 1024;
    private const int MaxFiles = 6;

    private bool _isReadOnly;
    private List<MediaSlotModel> _allSlots = new();

    public bool IsEditable => !_isReadOnly;
    public bool IsReadOnly => _isReadOnly;

    // Mostra na tela apenas os arquivos que não foram marcados para exclusão
    public ObservableCollection<MediaSlotModel> ActiveSlots { get; set; } = new();

    /// <summary>Remove mode: shows the trash button on each file (toggled by the pen).</summary>
    private bool _isEditModeActive;
    public bool IsEditModeActive
    {
        get => _isEditModeActive;
        set
        {
            _isEditModeActive = value;
            OnPropertyChanged();
            foreach (MediaSlotModel slot in _allSlots)
                slot.ShowRemove = value && IsEditable;
        }
    }

    private void OnToggleEditModeTapped(object sender, TappedEventArgs e)
    {
        IsEditModeActive = !IsEditModeActive;
    }

    private bool HasMedia => ActiveSlots.Count > 0;

    // Adding never needs the pen: the "+" is there whenever the transaction is editable.
    public bool CanAddMedia => IsEditable && ActiveSlots.Count < MaxFiles;
    public bool ShowEmptyAddTile => IsEditable && !HasMedia;
    public bool ShowAddButton => CanAddMedia && HasMedia;
    public bool ShowEmptyReadOnly => IsReadOnly && !HasMedia;
    public bool ShowPenIcon => IsEditable && HasMedia;

    private void NotifyMediaStateChanged()
    {
        if (!HasMedia) IsEditModeActive = false;
        OnPropertyChanged(nameof(CanAddMedia));
        OnPropertyChanged(nameof(ShowEmptyAddTile));
        OnPropertyChanged(nameof(ShowAddButton));
        OnPropertyChanged(nameof(ShowEmptyReadOnly));
        OnPropertyChanged(nameof(ShowPenIcon));
    }

    public TransactionMediaPage()
    {
        InitializeComponent();
        BindingContext = this;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        // ApplyQueryAttributes é chamado ANTES de OnAppearing e antes da página
        // estar no visual tree — apenas guardamos os dados aqui.
        // O RefreshActiveSlots() é chamado em OnAppearing, quando o CollectionView
        // já existe e consegue receber os itens.
        if (query.TryGetValue("isReadOnly", out var ro) && ro is bool isRo)
        {
            _isReadOnly = isRo;
        }

        if (query.TryGetValue("mediaSlots", out var slotsObj) && slotsObj is List<MediaSlotModel> slots)
        {
            // Work on a copy: "Cancelar" must leave the transaction's media untouched;
            // only "Salvar" hands the edited list back.
            _allSlots = slots.Select(slot => slot.Clone()).ToList();
        }

        // Recebe a lista atualizada devolvida pela tela de mídias ao voltar
        if (query.TryGetValue("updatedMediaSlots", out var updatedObj) && updatedObj is List<MediaSlotModel> updatedSlots)
        {
            _allSlots = updatedSlots;
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        BottomNav.SetActiveTab(Controls.BottomNavBar.NavTab.Details);

        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(IsReadOnly));

        RefreshActiveSlots();
    }

    private void RefreshActiveSlots()
    {
        ActiveSlots.Clear();
        foreach (var slot in _allSlots.Where(s => !s.IsDeleted))
        {
            slot.ShowRemove = IsEditModeActive && IsEditable;
            ActiveSlots.Add(slot);
        }
        NotifyMediaStateChanged();
    }

    private async void OnAddMediaTapped(object sender, TappedEventArgs e)
    {
        if (!CanAddMedia) return;

        try
        {
            var customFileType = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
            {
                { DevicePlatform.Android, new[] { "image/*", "application/pdf" } }
            });

            var options = new PickOptions
            {
                PickerTitle = "Selecione Imagens ou PDFs (Até 6)",
                FileTypes = customFileType
            };

            // Permite seleção múltipla!
            var results = await FilePicker.Default.PickMultipleAsync(options);

            if (results != null)
            {
                foreach (var result in results)
                {
                    if (ActiveSlots.Count >= MaxFiles)
                    {
                        await DisplayAlertAsync("Limite", "Você atingiu o limite máximo de 6 mídias.", "OK");
                        break;
                    }

                    // Same limit as the API (10 MB per file): reject before uploading.
                    if (new FileInfo(result.FullPath).Length > MaxFileSizeBytes)
                    {
                        await DisplayAlertAsync("Arquivo muito grande", $"\"{result.FileName}\" tem mais de 10 MB e não foi adicionado.", "OK");
                        continue;
                    }

                    var newSlot = new MediaSlotModel
                    {
                        LocalPath = result.FullPath,
                        FileName = result.FileName
                    };

                    newSlot.ShowRemove = IsEditModeActive && IsEditable;
                    _allSlots.Add(newSlot);
                    ActiveSlots.Add(newSlot);
                }
                NotifyMediaStateChanged();
            }
        }
        catch (Exception)
        {
            // Usuário cancelou ou o sistema negou permissão
        }
    }

    private async void OnMediaItemTapped(object sender, TappedEventArgs e)
    {
        if (e.Parameter is MediaSlotModel slot)
        {
            try
            {
                if (!string.IsNullOrEmpty(slot.LocalPath) && File.Exists(slot.LocalPath))
                {
                    // Abre o arquivo físico local (caso o usuário tenha acabado de adicionar da galeria)
                    await Launcher.Default.OpenAsync(new OpenFileRequest
                    {
                        Title = slot.FileName ?? "Documento",
                        File = new ReadOnlyFile(slot.LocalPath)
                    });
                }
                else if (!string.IsNullOrEmpty(slot.RemoteUrl))
                {
                    // COMO É UMA URL REMOTA: 
                    // 1. Resolvemos a URL
                    string targetUri = AppConstants.ResolveStorageUrl(slot.RemoteUrl);

                    if (Uri.TryCreate(targetUri, UriKind.Absolute, out var uri))
                    {
                        // 2. Avisamos o usuário que o arquivo está carregando
                        await Toast.Make("Abrindo arquivo...", ToastDuration.Short).Show();

                        // 3. Baixamos o arquivo do storage (URL assinada) direto para o celular
                        using var client = new HttpClient();
                        var response = await client.GetAsync(uri);
                        response.EnsureSuccessStatusCode();

                        byte[] fileBytes = await response.Content.ReadAsByteArrayAsync();

                        // 4. Salvamos o arquivo com um nome SEGURO e CURTO no Cache
                        string extension = slot.IsPdf ? ".pdf" : ".jpg";

                        // Geramos um nome único, limpo e curto. Ignoramos o slot.FileName original
                        // porque ele pode estar poluído com tokens de segurança da URL pré-assinada.
                        string safeFileName = $"doc_{Guid.NewGuid().ToString("N").Substring(0, 8)}{extension}";

                        string cacheFilePath = Path.Combine(FileSystem.CacheDirectory, safeFileName);

                        await File.WriteAllBytesAsync(cacheFilePath, fileBytes);

                        // 5. Pedimos para o celular abrir o arquivo LOCAL
                        await Launcher.Default.OpenAsync(new OpenFileRequest
                        {
                            // O título é exibido na barrinha da Galeria/Leitor
                            Title = "Documento Pontuei",
                            File = new ReadOnlyFile(cacheFilePath)
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Erro ao abrir mídia: {ex.Message}");
                await DisplayAlertAsync("Erro", "Não foi possível abrir o arquivo. Verifique sua conexão ou se possui um aplicativo compatível instalado.", "OK");
            }
        }
    }

    private async void OnRemoveMediaTapped(object sender, TappedEventArgs e)
    {
        if (!IsEditable) return;

        if (e.Parameter is MediaSlotModel slot)
        {
            bool confirm = await DisplayAlertAsync("Remover", "Deseja remover este arquivo?", "Sim", "Não");
            if (confirm)
            {
                slot.IsDeleted = true; // Marcamos como deletado para a API saber o que excluir depois
                RefreshActiveSlots();
            }
        }
    }

    private async void OnCancelTapped(object sender, TappedEventArgs e)
    {
        await Shell.Current.GoToAsync("..");
    }

    private async void OnSaveTapped(object sender, TappedEventArgs e)
    {
        // Devolvemos a lista completa (incluindo os marcados como IsDeleted)
        var navParams = new Dictionary<string, object>
        {
            { "updatedMediaSlots", _allSlots }
        };
        await Shell.Current.GoToAsync("..", navParams);
    }
}

// ── MODELO DO ESTADO LOCAL DA MÍDIA ──
public class MediaSlotModel : INotifyPropertyChanged
{
    // Trash button on the tile: only in edit mode (pen) of an editable transaction.
    private bool _showRemove;
    public bool ShowRemove
    {
        get => _showRemove;
        set
        {
            if (_showRemove == value) return;
            _showRemove = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowRemove)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Guid? OriginalMediaId { get; set; }
    public string? RemoteUrl { get; set; }
    public string? LocalPath { get; set; }
    public string? FileName { get; set; }
    public bool IsDeleted { get; set; }
    public TransactionMediaFileType FileType { get; set; }

    public bool IsPdf
    {
        get
        {
            if (FileType == TransactionMediaFileType.Pdf) return true;
            if (!string.IsNullOrEmpty(LocalPath) && LocalPath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrEmpty(RemoteUrl))
            {
                // A URL pode ser pré-assinada (com query params ?X-Amz-...), então
                // checamos o path da URI em vez de fazer EndsWith na string completa.
                if (Uri.TryCreate(RemoteUrl, UriKind.Absolute, out var uri))
                    return uri.AbsolutePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

                // Fallback para paths relativos armazenados no banco (sem http)
                return RemoteUrl.Contains(".pdf", StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }
    }

    public bool IsImage => !IsPdf;

    public ImageSource? DisplayImage
    {
        get
        {
            if (IsPdf) return null;
            if (!string.IsNullOrEmpty(LocalPath)) return ImageSource.FromFile(LocalPath);
            if (!string.IsNullOrEmpty(RemoteUrl))
            {
                string resolvedUrl = AppConstants.ResolveStorageUrl(RemoteUrl);
                if (!string.IsNullOrEmpty(resolvedUrl) && Uri.TryCreate(resolvedUrl, UriKind.Absolute, out var uri))
                    return ImageSource.FromUri(uri);
            }
            return null;
        }
    }

    public MediaSlotModel Clone()
    {
        MediaSlotModel copy = (MediaSlotModel)MemberwiseClone();
        copy.PropertyChanged = null; // don't carry the original's UI subscriptions
        copy._showRemove = false;
        return copy;
    }
}