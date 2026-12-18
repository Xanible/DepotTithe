using System.Windows;
using DepotTithe.App.Views;
using DepotTithe.Core.Operations;

namespace DepotTithe.App.Services;

public sealed class WpfOperationConfirmationService : IOperationConfirmationService
{
    private readonly Func<Window?> _ownerProvider;

    public WpfOperationConfirmationService(Func<Window?> ownerProvider)
    {
        _ownerProvider = ownerProvider ?? throw new ArgumentNullException(nameof(ownerProvider));
    }

    public bool ConfirmOperation(GameOperationPlan plan)
    {
        ConfirmOperationDialog dialog = new(plan);
        Window? owner = _ownerProvider();
        if (owner is not null && owner.IsLoaded)
        {
            dialog.Owner = owner;
        }

        return dialog.ShowDialog() == true;
    }
}
