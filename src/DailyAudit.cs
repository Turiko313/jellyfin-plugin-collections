using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CollectionsAudit;

public sealed class DailyAudit(ICollectionManager collections, ILibraryManager library, IApplicationPaths paths,
    IFileSystem fileSystem, ITaskManager tasks, ILogger<DailyAudit> logger) : IScheduledTask
{
    public string Name => "Préparer les fusions de collections";
    public string Key => "CollectionsAuditReadOnly";
    public string Category => "Collections sans doublons";
    public string Description => "Prépare la sélection à valider dans le tableau de bord. Aucune fusion automatique.";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(6).Ticks
        };
    }

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        await AuditService.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var service = new AuditService(collections, library, paths, fileSystem, tasks);
            var count = service.Prepare(cancellationToken);
            logger.LogInformation("Collections sans doublons : {Count} paire(s) proposée(s). Aucune fusion lancée.", count);
            progress.Report(100);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Préparation interrompue. Vérifiez les tâches en cours et les dossiers. " + ex.GetType().Name);
        }
        finally { AuditService.Gate.Release(); }
    }
}
