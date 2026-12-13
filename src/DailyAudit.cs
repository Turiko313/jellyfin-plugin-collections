using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CollectionsAudit;

// Only aggregate counts go into the server log. No mutations in background jobs.
public sealed class DailyAudit(ILibraryManager library, ILogger<DailyAudit> logger) : IScheduledTask
{
    public string Name => "Vérifier les doublons de collections";
    public string Key => "CollectionsAuditReadOnly";
    public string Category => "Collections sans doublons";
    public string Description => "Compte les groupes TMDb en double dans le journal. Aucune fusion automatique.";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(6).Ticks
        };
    }

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var boxes = library.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.BoxSet], Recursive = true });
        var groups = boxes.Select(b => b.ProviderIds.GetValueOrDefault("Tmdb"))
            .Where(id => int.TryParse(id, out int n) && n > 0).GroupBy(id => id).Count(g => g.Count() > 1);
        cancellationToken.ThrowIfCancellationRequested();
        if (groups > 0) logger.LogWarning("Collections sans doublons — {Count} groupe(s) TMDb à examiner dans le tableau de bord.", groups);
        else logger.LogInformation("Collections sans doublons — aucun identifiant TMDb répété.");
        progress.Report(100);
        return Task.CompletedTask;
    }
}
