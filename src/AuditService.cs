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

internal sealed partial class AuditService(ICollectionManager collections, ILibraryManager library,
    IApplicationPaths paths, IFileSystem fileSystem, MediaBrowser.Model.Tasks.ITaskManager tasks)
{
    internal static readonly SemaphoreSlim Gate = new(1, 1);
    private string Root => Path.Combine(paths.DataPath, "collections");
    private string Vault => Path.Combine(paths.DataPath, "collections-audit");
    private string Location(Guid id) => Path.Combine(Vault, id.ToString("N"));
    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string Stamp(Card a, Card b) => Digest(string.Join("|", new[] { a, b }.OrderBy(x => x.Id).Select(x => x.Stamp)));
    private static Guid[] Ids(Card card) => card.Members.Select(m => m.Id).Order().ToArray();
    private static void Require(bool ok, string error)
    {
        if (!ok) throw new ReviewException(error);
    }

    private BoxSet[] All() => library.GetItemList(new InternalItemsQuery
    {
        IncludeItemTypes = [BaseItemKind.BoxSet],
        Recursive = true
    }).OfType<BoxSet>().ToArray();

    private static bool Plain(string path) => (System.IO.File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
    private static string[] Files(string dir)
    {
        Require(Directory.Exists(dir) && Plain(dir), "Dossier absent ou lien symbolique.");
        var files = Directory.GetFileSystemEntries(dir);
        foreach (var file in files)
        {
            Require(System.IO.File.Exists(file) && Plain(file) &&
                (Path.GetFileName(file) == "collection.xml" || Path.GetExtension(file).ToLowerInvariant() is
                    ".jpg" or ".jpeg" or ".webp" or ".png" or ".avif"), "Contenu du dossier à examiner manuellement.");
        }
        return files;
    }

    private Card Read(BoxSet box) => Read(box, false);

    private Card Read(BoxSet box, bool empty)
    {
        var tmdb = box.ProviderIds.TryGetValue("Tmdb", out var value) ? value : "";
        var title = box.Name ?? "Sans titre";
        var children = box.GetLinkedChildren();
        var members = children.Select(m => new Member(m.Id,
            m.Name + (m.ProductionYear.HasValue ? " (" + m.ProductionYear + ")" : ""))).OrderBy(m => m.Id).ToArray();
        string? block = null;
        string hash = "";
        try
        {
            Require(Directory.Exists(Root) && Plain(Root) && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(box.Path)) == Root
                && Path.GetFileName(box.Path).EndsWith("[boxset]", StringComparison.OrdinalIgnoreCase), "Emplacement non standard.");
            var files = Files(box.Path);
            var xml = Path.Combine(box.Path, "collection.xml");
            Require(new FileInfo(xml).Length <= 4000000, "XML trop volumineux.");
            var bytes = System.IO.File.ReadAllBytes(xml);
            using var reader = XmlReader.Create(new MemoryStream(bytes), new XmlReaderSettings
            { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4000000 });
            var doc = XElement.Load(reader);
            var xmlId = doc.Element("TmdbId")?.Value ?? "";
            if (string.IsNullOrEmpty(tmdb)) tmdb = xmlId;
            hash = Convert.ToHexString(SHA256.HashData(bytes)) + string.Join(";", files.Order().Select(f => Path.GetFileName(f) + System.IO.File.GetLastWriteTimeUtc(f).Ticks));
            Require(!box.IsLocked && !string.Equals(doc.Element("LockData")?.Value, "true", StringComparison.OrdinalIgnoreCase), "Fiche verrouillée.");
            Require((empty && tmdb.Length == 0) || (int.TryParse(tmdb, out var n) && n > 0 && xmlId == tmdb), "Identifiant TMDb absent ou incohérent.");
            var links = doc.Descendants("CollectionItem").Select(e => e.Element("Path")?.Value).ToArray();
            Require(links.Length == members.Length && links.All(p => !string.IsNullOrEmpty(p))
                && links.Order().SequenceEqual(children.Select(m => m.Path).Order())
                && children.All(m => m is Movie && System.IO.File.Exists(m.Path)), "Liens manquants ou contenus non vérifiés.");
            // Show the saved order used by the comparison, instead of sorting by internal IDs.
            var positions = links.Select((path, index) => (path, index))
                .ToDictionary(x => x.path!, x => x.index, StringComparer.Ordinal);
            var order = children.ToDictionary(m => m.Id, m => positions[m.Path]);
            members = members.OrderBy(m => order[m.Id]).ToArray();
            if (empty)
            {
                Require(doc.Name == "Item" && !string.IsNullOrWhiteSpace(doc.Element("LocalTitle")?.Value)
                    && !doc.Descendants().Any(e => e.Name.LocalName is "CollectionItem" or "Path" or "LinkedChild")
                    && !doc.Elements("CollectionItems").Any(e => e.HasElements || !string.IsNullOrWhiteSpace(e.Value))
                    && members.Length == 0 && box.LinkedChildren.Length == 0 && !box.Children.Any()
                    && box.LockedFields.Length == 0, "Fiche protégée ou liens à vérifier.");
                hash += string.Join("|", files.Order().Select(ImageHash));
            }
            else Require(members.Length > 0, "Collection vide, contrôle manuel requis.");
        }
        catch (ReviewException ex) { block = ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or ArgumentException)
        { block = "Dossier ou XML inaccessible."; }
        var card = new Card(box.Id, title, tmdb, members, block, !string.IsNullOrEmpty(box.PrimaryImagePath), "");
        return card with { Stamp = Digest(JsonSerializer.Serialize(card) + hash) };
    }

    private IEnumerable<Snapshot> History()
    {
        if (!Directory.Exists(Vault)) yield break;
        Require(Plain(Vault), "Dossier de sauvegarde invalide.");
        foreach (var dir in Directory.EnumerateDirectories(Vault))
        {
            if (!Guid.TryParseExact(Path.GetFileName(dir), "N", out var id) || !Plain(dir)) continue;
            var file = Path.Combine(dir, "operation.json");
            if (!System.IO.File.Exists(file) || !Plain(file)) continue;
            var s = JsonSerializer.Deserialize<Snapshot>(System.IO.File.ReadAllBytes(file));
            if (s?.Id == id) yield return s;
        }
    }

    private void Save(Snapshot s)
    {
        var file = Path.Combine(Location(s.Id), "operation.json");
        var tmp = file + "." + Guid.NewGuid().ToString("N");
        using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
        {
            JsonSerializer.Serialize(stream, s);
            stream.Flush(true);
        }
        System.IO.File.Move(tmp, file, true);
    }

    private static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Files(from))
        {
            var next = Path.Combine(to, Path.GetFileName(file));
            System.IO.File.Copy(file, next);
            using var first = System.IO.File.OpenRead(file);
            using var second = System.IO.File.OpenRead(next);
            Require(SHA256.HashData(first).SequenceEqual(SHA256.HashData(second)), "Échec de vérification de la sauvegarde.");
        }
    }

    // Jellyfin can update its index before the XML writer finishes.
    private async Task<Card> Confirm(Guid id, string tmdb, Guid[] expected)
    {
        foreach (var delay in new[] { 0, 200, 500, 1000, 1800 })
        {
            if (delay > 0) await Task.Delay(delay).ConfigureAwait(false);
            if (library.GetItemById<BoxSet>(id) is not { } box) continue;
            var card = Read(box);
            if (card.Block is null && card.Tmdb == tmdb && Ids(card).SequenceEqual(expected)) return card;
        }
        throw new ReviewException("La base et la fiche XML ne concordent pas. Vérifiez la sauvegarde avant de poursuivre.");
    }

    private async Task Refresh()
    {
        var folder = await collections.GetCollectionsFolder(false).ConfigureAwait(false)
            ?? throw new ReviewException("Bibliothèque Collections introuvable.");
        var options = new MetadataRefreshOptions(new DirectoryService(fileSystem))
        {
            MetadataRefreshMode = MetadataRefreshMode.None,
            ImageRefreshMode = MetadataRefreshMode.None
        };
        await folder.ValidateChildren(new Progress<double>(), options, false, false, CancellationToken.None).ConfigureAwait(false);
    }

    internal async Task<object> Merge(Choice choice)
    {
        EnsureIdle();
        var all = All();
        var keep = all.SingleOrDefault(x => x.Id == choice.Keep);
        var drop = all.SingleOrDefault(x => x.Id == choice.Archive);
        if (keep is null || drop is null || keep.Id == drop.Id) throw new ReviewException("Sélection invalide.");
        var a = Detailed(keep).Card; var b = Detailed(drop).Card;
        Require(a.Block is null && b.Block is null && keep.Path != drop.Path && a.Tmdb == b.Tmdb && Stamp(a, b) == choice.Stamp,
            "Les fiches ont changé ou sont protégées. Relancez l’analyse.");
        Require(all.Select(Read).Count(c => c.Tmdb == a.Tmdb) == 2, "Plus de deux fiches, contrôle manuel requis.");
        Require(!History().Any(op => op.Tmdb == a.Tmdb && op.Status == "En cours"), "Vérifiez la restauration de l’opération précédente.");
        var added = Ids(b).Except(Ids(a)).ToArray();
        Require(added.Length == 0 || keep.ProviderIds.GetValueOrDefault("Tmdb") == a.Tmdb,
            "Identifiant TMDb non synchronisé. Actualisez la fiche avant de modifier ses liens.");
        var s = new Snapshot(Guid.NewGuid(), DateTime.UtcNow, a.Name, a.Tmdb, a.Id, b.Id,
            Path.GetFileName(drop.Path), Ids(a), added, Ids(b), "En cours");
        Directory.CreateDirectory(Vault);
        Require(Plain(Vault), "Sauvegarde inaccessible.");
        var dir = Location(s.Id);
        Directory.CreateDirectory(dir);
        Copy(keep.Path, Path.Combine(dir, "keep"));
        Copy(drop.Path, Path.Combine(dir, "duplicate"));
        Require(Stamp(Detailed(keep).Card, Detailed(drop).Card) == choice.Stamp, "Les fiches ont changé pendant la copie.");
        Save(s);
        if (added.Length > 0) await collections.AddToCollectionAsync(a.Id, added).ConfigureAwait(false);
        var expected = Ids(a).Union(Ids(b)).Order().ToArray();
        await Confirm(a.Id, a.Tmdb, expected).ConfigureAwait(false);
        var latest = library.GetItemById<BoxSet>(b.Id);
        Require(latest is not null && latest.Path == drop.Path && Detailed(latest).Card.Stamp == b.Stamp,
            "Fusion non confirmée. Aucune fiche archivée.");
        EnsureIdle();
        Directory.Move(drop.Path, Path.Combine(dir, "archive"));
        await Refresh().ConfigureAwait(false);
        await Confirm(a.Id, a.Tmdb, expected).ConfigureAwait(false);
        Require(All().All(x => x.Id != b.Id),
                "Actualisation incomplète. Vérifiez la sauvegarde.");
        Save(s with { Status = "Fusionnée" });
        return new { Success = true, Added = added.Length, Backup = s.Id };
    }

    internal async Task<object> Restore(Guid id)
    {
        var s = History().SingleOrDefault(x => x.Id == id);
        if (s is null || s.Status == "Restaurée") throw new ReviewException("Sauvegarde non disponible.");
        if (s.Empty) return await RestoreEmpty(s).ConfigureAwait(false);
        var keep = library.GetItemById<BoxSet>(s.Keep) ?? throw new ReviewException("Fiche conservée introuvable.");
        var current = Read(keep);
        Require(s.ArchivedMembers.All(mid => library.GetItemById(mid) is Movie film && System.IO.File.Exists(film.Path)),
            "Un fichier vidéo est indisponible. Vérifiez les bibliothèques avant de restaurer.");
        Require(current.Block is null && current.Tmdb == s.Tmdb &&
            !Ids(current).Except(s.Before.Union(s.Added)).Any() && s.Before.All(Ids(current).Contains),
            "Contenu modifié depuis la fusion, restauration manuelle requise.");
        Require(s.Original == Path.GetFileName(s.Original) && s.Original.EndsWith("[boxset]", StringComparison.OrdinalIgnoreCase),
            "Sauvegarde invalide.");
        var original = Path.Combine(Root, s.Original);
        var source = Path.Combine(Location(id), "duplicate");
        Files(source);
        var backup = Path.Combine(source, "collection.xml");
        var root = XElement.Load(backup);
        Require(root.Element("TmdbId")?.Value == s.Tmdb, "Sauvegarde incohérente.");
        var archived = Path.Combine(Location(id), "archive");
        if (Directory.Exists(archived))
        {
            Require(!Directory.Exists(original), "Une nouvelle fiche occupe cet emplacement.");
            Files(archived);
            Directory.Move(archived, original);
        }
        await Refresh().ConfigureAwait(false);
        var restored = All().SingleOrDefault(x => x.Path == original) ?? throw new ReviewException("Fiche à réindexer avant de continuer.");
        Require(restored.Id == s.Archive && !restored.IsLocked, "Fiche différente ou verrouillée.");
        var oldId = restored.ProviderIds.GetValueOrDefault("Tmdb");
        Require((string.IsNullOrEmpty(oldId) || oldId == s.Tmdb) && root.Element("TmdbId")?.Value == s.Tmdb,
                "Identifiant de restauration différent.");
        var actual = restored.GetLinkedChildren().Select(m => m.Id).ToArray();
        Require(!actual.Except(s.ArchivedMembers).Any(), "La fiche contient de nouveaux membres.");
        var missing = s.ArchivedMembers.Except(actual).ToArray();
        if (missing.Length > 0 || string.IsNullOrEmpty(oldId))
        {
            restored.ProviderIds["Tmdb"] = s.Tmdb;
            restored.Name = root.Element("LocalTitle")?.Value ?? restored.Name;
            restored.Overview = root.Element("Overview")?.Value ?? restored.Overview;
            await restored.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None).ConfigureAwait(false);
            if (missing.Length > 0) await collections.AddToCollectionAsync(restored.Id, missing).ConfigureAwait(false);
        }
        await Confirm(s.Archive, s.Tmdb, s.ArchivedMembers).ConfigureAwait(false);
        current = Read(library.GetItemById<BoxSet>(s.Keep)!);
        Require(current.Block is null && current.Tmdb == s.Tmdb && s.Before.All(Ids(current).Contains) &&
            !Ids(current).Except(s.Before.Union(s.Added)).Any(), "Fiche modifiée pendant la restauration.");
        var remove = Ids(current).Intersect(s.Added).ToArray();
        if (remove.Length > 0) await collections.RemoveFromCollectionAsync(s.Keep, remove).ConfigureAwait(false);
        await Confirm(s.Keep, s.Tmdb, s.Before).ConfigureAwait(false);
        Save(s with { Status = "Restaurée" });
        return new { Success = true };
    }
}
