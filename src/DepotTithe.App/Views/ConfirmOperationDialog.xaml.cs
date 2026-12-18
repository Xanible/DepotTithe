using System.Windows;
using DepotTithe.App.Formatting;
using DepotTithe.Core.Compression;
using DepotTithe.Core.Operations;

namespace DepotTithe.App.Views;

public partial class ConfirmOperationDialog : Window
{
    public ConfirmOperationDialog(GameOperationPlan plan)
    {
        InitializeComponent();

        bool isCompress = plan.Operation == CompactOperationKind.Compress;
        Title = $"DepotTithe — Confirm {(isCompress ? "Compression" : "Restoration")}";
        SubtitleText.Text = $"{plan.Game?.Name ?? "Unknown"} (AppID {plan.RequestedAppId})";
        OperationText.Text = isCompress
            ? $"COMPRESS (Force={plan.Force}, SkipIncompExt={plan.SkipIncompressibleExtensions})"
            : "RESTORE / DECOMPRESS (Lossless WOF Removal)";
        EngineText.Text = $"{plan.Backend} / {plan.Algorithm}";
        PathText.Text = plan.Game?.ResolvedInstallPath ?? "<none>";
        FileCountText.Text = $"{plan.PlannedActionFileCount:N0} planned ({plan.AlreadyInDesiredStateCount:N0} already in state, {plan.ExcludedByExtensionCount:N0} excluded ext)";
        SkipCountText.Text = $"{plan.SkippedBySafetyCount:N0} reparse/hardlink/protected entries skipped";
        HeadroomText.Text = $"Required {ByteFormat.FormatBytes(plan.RequiredFreeSpaceBytes)} / Available {(plan.AvailableFreeSpaceBytes.HasValue ? ByteFormat.FormatBytes(plan.AvailableFreeSpaceBytes.Value) : "n/a")}";
        ConfirmButton.Content = isCompress ? "Confirm & Compress" : "Confirm & Restore";
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        DarkTitleBarHelper.Apply(this);
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
