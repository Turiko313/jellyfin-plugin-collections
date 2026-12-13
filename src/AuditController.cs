using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CollectionsAudit;

public record EmptyChoice(Guid Id, string Stamp);
public record Choice(Guid Keep, Guid Archive, string Stamp);
public record Member(Guid Id, string Title);
public record Card(Guid Id, string Name, string Tmdb, Member[] Members, string? Block, bool Poster, string Stamp);
public record Snapshot(Guid Id, DateTime Created, string Name, string Tmdb, Guid Keep, Guid Archive,
    string Original, Guid[] Before, Guid[] Added, Guid[] ArchivedMembers, string Status, bool Empty = false);
internal sealed class ReviewException(string detail) : Exception(detail);

[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("CollectionsAudit")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AuditController(ICollectionManager collections, ILibraryManager library,
    IApplicationPaths paths, IFileSystem fileSystem, MediaBrowser.Model.Tasks.ITaskManager tasks, ILogger<AuditController> logger) : ControllerBase
{
    private readonly AuditService service = new(collections, library, paths, fileSystem, tasks);

    private async Task<IActionResult> Exclusive(Func<Task<object>> action)
    {
        if (!await AuditService.Gate.WaitAsync(0).ConfigureAwait(false)) return Conflict(new { Message = "Une opération est déjà en cours." });
        try { return Ok(await action().ConfigureAwait(false)); }
        catch (ReviewException ex) { return Conflict(new { Message = ex.Message }); }
        catch (Exception ex)
        {
            logger.LogError("Collections sans doublons : opération interrompue ({Type})", ex.GetType().Name);
            return StatusCode(500, new { Message = "Opération interrompue. Relancez l’analyse et vérifiez les sauvegardes." });
        }
        finally { AuditService.Gate.Release(); }
    }

    [HttpGet]
    public Task<IActionResult> Scan() => Exclusive(() => Task.FromResult<object>(service.Scan()));

    [HttpPost("Merge")]
    public Task<IActionResult> Merge([FromBody] Choice choice) => Exclusive(() => service.Merge(choice));

    [HttpPost("Batch")]
    public Task<IActionResult> Batch([FromBody] Choice[] choices) =>
        Exclusive(() => service.Batch(choices, HttpContext.RequestAborted));

    [HttpPost("ArchiveEmpty")]
    public Task<IActionResult> ArchiveEmpty([FromBody] EmptyChoice[] choices) =>
        Exclusive(() => service.ArchiveEmpty(choices, HttpContext.RequestAborted));

    [HttpPost("Restore/{id:guid}")]
    public Task<IActionResult> Restore(Guid id) => Exclusive(() => service.Restore(id));
}
