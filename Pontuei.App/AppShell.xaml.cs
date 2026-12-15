using Pontuei.App.Services;
using Pontuei.App.Views;

namespace Pontuei.App;

public partial class AppShell : Shell
{
    /// <summary>A push to the same place within this window is a double tap, not a new navigation.</summary>
    private static readonly TimeSpan DuplicatePushWindow = TimeSpan.FromMilliseconds(1000);

    private string? _lastPushTarget;
    private DateTime _lastPushAtUtc;

    public AppShell()
    {
        InitializeComponent();
        RegisterRoutes();
    }

    private static void RegisterRoutes()
    {
        Routing.RegisterRoute("reorder-programs", typeof(ReorderProgramsPage));
        Routing.RegisterRoute("transaction-detail", typeof(TransactionDetailPage));
        Routing.RegisterRoute("transaction-media", typeof(TransactionMediaPage));
        Routing.RegisterRoute("settings", typeof(SettingsPage));
        Routing.RegisterRoute("program-selection", typeof(ProgramSelectionPage));
    }

    protected override async void OnNavigating(ShellNavigatingEventArgs args)
    {
        base.OnNavigating(args);
        if (args.Cancelled) return;

        // A quick double tap on a card/button would push the same page twice.
        if (args.Source == ShellNavigationSource.Push)
        {
            string target = args.Target?.Location.OriginalString ?? string.Empty;
            DateTime now = DateTime.UtcNow;
            if (target == _lastPushTarget && now - _lastPushAtUtc < DuplicatePushWindow)
            {
                args.Cancel();
                return;
            }
            _lastPushTarget = target;
            _lastPushAtUtc = now;
            return;
        }

        if (args.Source == ShellNavigationSource.Insert || !HasUnsavedPageToClose(args.Source))
            return;

        // Leaving a form with edits (back button, home button, tab switch...): ask first.
        ShellNavigatingDeferral deferral = args.GetDeferral();
        try
        {
            bool discard = await CurrentPage.DisplayAlertAsync(
                "Descartar alterações?",
                "Você tem alterações que ainda não foram salvas. Se sair agora, elas serão perdidas.",
                "Descartar", "Continuar editando");

            if (!discard) args.Cancel();
        }
        finally
        {
            deferral.Complete();
        }
    }

    /// <summary>
    /// Whether this navigation would close a page with unsaved edits. A back press only closes the
    /// page on top; anything else (going home, switching tabs) may drop the whole stack.
    /// </summary>
    private bool HasUnsavedPageToClose(ShellNavigationSource source)
    {
        // Session gone (logout, expired token): nothing to protect.
        if (!AuthService.IsAuthenticated) return false;

        if (source == ShellNavigationSource.Pop)
            return CurrentPage is IUnsavedChangesGuard { HasUnsavedChanges: true };

        return Navigation.NavigationStack.OfType<IUnsavedChangesGuard>().Any(page => page.HasUnsavedChanges);
    }
}
