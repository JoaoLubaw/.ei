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

public partial class TransactionMediaPage : BasePage, IQueryAttributable, IUnsavedChangesGuard
{
    private const long MaxFileSizeBytes = 10 * 1024 * 1024;
    private const int MaxFiles = 6;

    /// <summary>One client for opening remote files (a new HttpClient per tap leaks sockets).</summary>
    private static readonly HttpClient DownloadClient = new() { Timeout = TimeSpan.FromSeconds(60) };

    /// <summary>Files already downloaded in this app session, by media id: opening again is instant.</summary>
    private static readonly Dictionary<Guid, string> DownloadedFiles = new();

    private string _initialSignature = string.Empty;
    private bool _isClosing;
    private bool _isOpeningFile;

    /// <summary>Files added or removed and not confirmed yet (AppShell asks before dropping them).</summary>
    public bool HasUnsavedChanges => !_isClosing && IsEditable && BuildSignature() != _initialSignature;

    private string BuildSignature() => string.Join(",",
        _allSlots.Where(s => !s.IsDeleted).Select(s => s.OriginalMediaId?.ToString() ?? s.LocalPath));

    private bool _isReadOnly;
    private List<MediaSlotModel> _allSlots = new();

    public bool IsEditable => !_isReadOnly;

    /// <summary>Closed transactions: until when the receipts are kept (or that they were deleted).</summary>
    public string? RetentionNote { get; private set; }
    public bool HasRetentionNote => !string.IsNullOrEmpty(RetentionNote);
    public bool IsReadOnly => _isReadOnly;

    // Mostra na tela apenas os arquivos que não foram marcados para exclusão
    public ObservableCollection<MediaSlotModel> ActiveSlots { get; set; } = new();

    private bool HasMedia => ActiveSlots.Count > 0;

    // Adding never needs the pen: the "+" is there whenever the transaction is editable.
    public bool CanAddMedia => IsEditable && ActiveSlots.Count < MaxFiles;
    public bool ShowEmptyAddTile => IsEditable && !HasMedia;
    public bool ShowAddButton => CanAddMedia && HasMedia;
    public bool ShowEmptyReadOnly => IsReadOnly && !HasMedia;
    public string CountText => $"{ActiveSlots.Count} de {MaxFiles} arquivos";

    private void NotifyMediaStateChanged()
    {
        OnPropertyChanged(nameof(CanAddMedia));
        OnPropertyChanged(nameof(ShowEmptyAddTile));
        OnPropertyChanged(nameof(ShowAddButton));
        OnPropertyChanged(nameof(ShowEmptyReadOnly));
        OnPropertyChanged(nameof(CountText));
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

        RetentionNote = query.TryGetValue("retentionNote", out var note) ? note as string : null;
        OnPropertyChanged(nameof(RetentionNote));
        OnPropertyChanged(nameof(HasRetentionNote));

        if (query.TryGetValue("mediaSlots", out var slotsObj) && slotsObj is List<MediaSlotModel> slots)
        {
            // Work on a copy: "Cancelar" must leave the transaction's media untouched;
            // only "Salvar" hands the edited list back.
            _allSlots = slots.Select(slot => slot.Clone()).ToList();
            _initialSignature = BuildSignature();
        }

    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        BottomNav.SetActiveTab(Controls.BottomNavBar.NavTab.Details);
        // Editing: Cancelar/Confirmar are the way out (the nav bar's home would drop the changes).
        BottomNav.IsVisible = IsReadOnly;

        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(IsReadOnly));

        RefreshActiveSlots();
    }

    private void RefreshActiveSlots()
    {
        ActiveSlots.Clear();
        foreach (var slot in _allSlots.Where(s => !s.IsDeleted))
        {
            slot.ShowRemove = IsEditable;
            ActiveSlots.Add(slot);
        }
        NotifyMediaStateChanged();
    }

    private bool _isPreparing;
    /// <summary>Picked photos are being resized/converted: shows a spinner, blocks a second pick.</summary>
    public bool IsPreparing
    {
        get => _isPreparing;
        private set { _isPreparing = value; OnPropertyChanged(); }
    }

    private async void OnAddMediaTapped(object sender, TappedEventArgs e)
    {
        if (!CanAddMedia || IsPreparing) return;

        IEnumerable<FileResult?>? results;
        try
        {
            var customFileType = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
            {
                { DevicePlatform.Android, new[] { "image/*", "application/pdf" } }
            });

            results = await FilePicker.Default.PickMultipleAsync(new PickOptions
            {
                PickerTitle = $"Selecione imagens ou PDFs (até {MaxFiles})",
                FileTypes = customFileType
            });
        }
        catch (Exception ex)
        {
            // User cancelled or the system denied access.
            System.Diagnostics.Debug.WriteLine($"[TransactionMediaPage] Picker: {ex.Message}");
            return;
        }

        if (results == null) return;

        List<string> rejected = new();
        bool reachedLimit = false;
        IsPreparing = true;
        try
        {
            foreach (FileResult? result in results)
            {
                if (result == null) continue;

                if (ActiveSlots.Count >= MaxFiles)
                {
                    reachedLimit = true;
                    break;
                }

                MediaSlotModel? slot = await PrepareSlotAsync(result);
                if (slot == null)
                {
                    rejected.Add(result.FileName);
                    continue;
                }

                slot.ShowRemove = IsEditable;
                _allSlots.Add(slot);
                ActiveSlots.Add(slot);
                NotifyMediaStateChanged();
            }
        }
        finally
        {
            IsPreparing = false;
            NotifyMediaStateChanged();
        }

        if (rejected.Count > 0)
        {
            await DisplayAlertAsync("Arquivo não adicionado",
                $"{string.Join(", ", rejected.Select(n => $"\"{n}\""))}: só são aceitas imagens e PDFs de até 10 MB.", "OK");
        }

        if (reachedLimit)
            await DisplayAlertAsync("Limite", $"Você atingiu o limite de {MaxFiles} arquivos. Os demais não foram adicionados.", "OK");
    }

    /// <summary>
    /// PDFs go as they are (up to the API's 10 MB). Images are resized and re-encoded as JPEG on the
    /// device (rotation applied, HEIC converted), so the upload is small and any camera format works.
    /// Null when the file can't be used.
    /// </summary>
    private static async Task<MediaSlotModel?> PrepareSlotAsync(FileResult result)
    {
        string path = result.FullPath;
        long size;
        try { size = new FileInfo(path).Length; }
        catch { return null; }

        if (UploadImagePreparer.IsPdf(path))
        {
            if (size > MaxFileSizeBytes) return null;
            return new MediaSlotModel { LocalPath = path, FileName = result.FileName, FileType = TransactionMediaFileType.Pdf };
        }

        if (size > UploadImagePreparer.MaxSourceBytes) return null;

        string? prepared = await UploadImagePreparer.PrepareAsync(path);
        if (prepared == null || new FileInfo(prepared).Length > MaxFileSizeBytes)
        {
            UploadImagePreparer.DeletePrepared(prepared);
            return null;
        }

        return new MediaSlotModel
        {
            LocalPath = prepared,
            FileName = Path.ChangeExtension(result.FileName, ".jpg"),
            FileType = TransactionMediaFileType.Image
        };
    }

    private async void OnMediaItemTapped(object sender, TappedEventArgs e)
    {
        if (e.Parameter is MediaSlotModel slot && !_isOpeningFile)
        {
            _isOpeningFile = true;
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
                        string? cacheFilePath = null;
                        if (slot.OriginalMediaId is Guid mediaId
                            && DownloadedFiles.TryGetValue(mediaId, out string? cached) && File.Exists(cached))
                        {
                            cacheFilePath = cached;
                        }

                        if (cacheFilePath == null)
                        {
                            await Toast.Make("Abrindo arquivo...", ToastDuration.Short).Show();

                            // Downloaded from storage (pre-signed URL), streamed straight to the cache folder.
                            using var response = await DownloadClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
                            response.EnsureSuccessStatusCode();

                            // Short, clean name: the URL's file name carries the pre-signed query.
                            // Images are stored as WebP by the API.
                            string extension = slot.IsPdf ? ".pdf" : ".webp";
                            cacheFilePath = Path.Combine(FileSystem.CacheDirectory, $"doc_{Guid.NewGuid():N}"[..12] + extension);

                            await using (var source = await response.Content.ReadAsStreamAsync())
                            await using (var target = File.Create(cacheFilePath))
                                await source.CopyToAsync(target);

                            if (slot.OriginalMediaId is Guid id) DownloadedFiles[id] = cacheFilePath;
                        }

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
            finally
            {
                _isOpeningFile = false;
            }
        }
    }

    private async void OnRemoveMediaTapped(object sender, TappedEventArgs e)
    {
        if (!IsEditable) return;

        if (e.Parameter is MediaSlotModel slot)
        {
            // A file just picked is easy to add again; one already saved asks first.
            bool alreadySaved = slot.OriginalMediaId.HasValue;
            if (alreadySaved && !await DisplayAlertAsync("Remover", "Deseja remover este arquivo? Ele será apagado ao salvar a transação.", "Remover", "Cancelar"))
                return;

            if (alreadySaved) slot.IsDeleted = true; // the API removes it when the transaction is saved
            else
            {
                _allSlots.Remove(slot);
                UploadImagePreparer.DeletePrepared(slot.LocalPath);
            }
            RefreshActiveSlots();
        }
    }

    private async void OnCancelTapped(object sender, TappedEventArgs e)
    {
        await Shell.Current.GoToAsync("..");
    }

    private async void OnSaveTapped(object sender, TappedEventArgs e)
    {
        // The whole list goes back (including the ones marked IsDeleted). Single-use parameters:
        // Shell must not deliver this list to the transaction page again on a later return.
        _isClosing = true;
        var navParams = new ShellNavigationQueryParameters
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