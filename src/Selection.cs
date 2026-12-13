using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.CollectionsAudit;

internal sealed partial class AuditService
{
    internal record Pair(Card[] Cards, string Kind, string Stamp, string? Review, bool Suggested, bool Prepared);
    internal record Report(int Total, Pair[] Groups, Card[] Empty, object[] History, DateTime? PreparedAt);
    private record Scheduled(DateTime Created, string[] Stamps);
    private record Detail(Card Card, string Art, string Metadata, string[] Order, DateTime Created);
    private string PlanFile => Path.Combine(Vault, "selection.json");

    private void EnsureIdle() => Require(!tasks.ScheduledTasks.Any(t =>
        t.ScheduledTask.Key is "RefreshLibrary" or "NextcloudBackupWeekly" && t.State != TaskState.Idle),
        "Une analyse ou une sauvegarde est en cours. Réessayez plus tard.");

    private static string ImageHash(string file)
    {
        Require(Plain(file), "Image inaccessible.");
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private Detail Detailed(BoxSet box)
    {
        var card = Read(box);
        var created = box.DateCreated;
        if (card.Block != null) return new(card, "", "", [], created);
        try
        {
            var images = Files(box.Path).Where(f => !f.EndsWith("collection.xml", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal).Select(f => Path.GetFileName(f) + ":" + ImageHash(f));
            var art = Digest(string.Join("|", images) + "#" +
                (string.IsNullOrEmpty(box.PrimaryImagePath) ? "" : ImageHash(box.PrimaryImagePath)));
            using var reader = XmlReader.Create(Path.Combine(box.Path, "collection.xml"), new XmlReaderSettings
                { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4000000 });
            var xml = XElement.Load(reader);
            var order = xml.Descendants("CollectionItem").Select(x => x.Element("Path")?.Value ?? "").ToArray();
            xml.Elements("Added").Remove();
            xml.Elements("CollectionItems").Remove();
            var meta = Digest(xml.ToString(SaveOptions.DisableFormatting) + "|" + box.Overview);
            var stamp = Digest(card.Stamp + art + meta + created.Ticks);
            return new(card with { Stamp = stamp }, art, meta, order, created);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or ArgumentException or ReviewException)
        {
            return new(card with { Block = "Images ou métadonnées non vérifiables." }, "", "", [], created);
        }
    }

    private static string? Reason(Detail[] list, string kind, Snapshot[] history)
    {
        if (list.Length != 2 || list.Any(x => x.Card.Block != null)) return "Contrôle manuel requis.";
        var a = list[0]; var b = list[1];
        if (history.Any(h => h.Tmdb == a.Card.Tmdb && h.Status == "En cours")) return "Opération inachevée à vérifier.";
        if (history.FirstOrDefault(h => h.Tmdb == a.Card.Tmdb)?.Status == "Restaurée") return "Paire précédemment restaurée.";
        var issues = new List<string>();
        if (a.Card.Name != b.Card.Name) issues.Add("noms différents");
        if (a.Art != b.Art) issues.Add("images différentes");
        if (a.Metadata != b.Metadata) issues.Add("métadonnées différentes");
        if (kind == "Fusion") issues.Add("films propres à chaque fiche");
        else if (!a.Order.Where(b.Order.ToHashSet(StringComparer.Ordinal).Contains).SequenceEqual(b.Order))
            issues.Add("ordre des films différent");
        return issues.Count == 0 ? null : "À choisir · " + string.Join(", ", issues);
    }

    internal Report Scan(CancellationToken ct = default)
    {
        var all = All().ToDictionary(x => x.Id);
        var cards = all.Values.Select(b => { ct.ThrowIfCancellationRequested(); return Read(b); }).ToArray();
        var history = History().OrderByDescending(h => h.Created).ToArray();
        Scheduled? last = null;
        if (File.Exists(PlanFile) && Plain(PlanFile))
        {
            try { last = JsonSerializer.Deserialize<Scheduled>(File.ReadAllBytes(PlanFile)); }
            catch (JsonException) { /* Rebuild from current server state. */ }
        }
        var groups = cards.Where(c => int.TryParse(c.Tmdb, out var n) && n > 0).GroupBy(c => c.Tmdb)
            .Where(g => g.Count() > 1).Select(g =>
            {
                ct.ThrowIfCancellationRequested();
                var details = g.Select(c => Detailed(all[c.Id])).OrderByDescending(x => x.Card.Members.Length)
                    .ThenByDescending(x => x.Card.Poster).ThenBy(x => x.Created).ThenBy(x => x.Card.Id).ToArray();
                var ordered = details.Select(x => x.Card).ToArray();
                var a = ordered[0]; var b = ordered[1];
                var kind = Ids(a).SequenceEqual(Ids(b)) ? "Identiques" : !Ids(b).Except(Ids(a)).Any() ? "Inclusion" : "Fusion";
                var stamp = Stamp(a, b);
                var reason = Reason(details, kind, history);
                if (ordered.Any(c => c.Tmdb != g.Key)) reason = "Identifiant modifié. Relancez le contrôle.";
                return new Pair(ordered, kind, stamp, reason, reason == null, reason == null && last?.Stamps?.Contains(stamp) == true);
            }).OrderBy(g => g.Cards[0].Name).ToArray();
        return new Report(cards.Length, groups, cards.Where(c => c.Members.Length == 0).Select(c => Read(all[c.Id], true)).OrderBy(c => c.Name).ToArray(),
            history.Select(s => (object)new { s.Id, s.Name, s.Created, s.Status, s.Empty }).ToArray(), last?.Created);
    }

    internal int Prepare(CancellationToken ct)
    {
        EnsureIdle();
        var report = Scan(ct);
        var plan = new Scheduled(DateTime.UtcNow, report.Groups.Where(g => g.Review == null).Select(g => g.Stamp).ToArray());
        Directory.CreateDirectory(Vault);
        Require(Plain(Vault), "Dossier de sélection invalide.");
        string tmp = PlanFile + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write)) JsonSerializer.Serialize(stream, plan);
            ct.ThrowIfCancellationRequested();
            File.Move(tmp, PlanFile, true);
        }
        finally { File.Delete(tmp); }
        return plan.Stamps.Length;
    }

    internal async Task<object> Batch(Choice[] choices, CancellationToken ct)
    {
        EnsureIdle();
        Require(choices.Length > 0 && choices.All(c => c != null) &&
            choices.SelectMany(c => new[] { c.Keep, c.Archive }).Distinct().Count() == 2 * choices.Length,
            "Sélection vide ou répétée.");
        var report = Scan(ct);
        foreach (var choice in choices)
        {
            var pair = report.Groups.SingleOrDefault(g => g.Stamp == choice.Stamp);
            Require(pair != null && pair.Cards.Length == 2 && pair.Cards.All(c => c.Block == null) &&
                pair.Cards.Any(c => c.Id == choice.Keep) && pair.Cards.Any(c => c.Id == choice.Archive)
                && !History().Any(h => h.Status == "En cours" && h.Tmdb == pair.Cards[0].Tmdb),
                "Sélection modifiée ou indisponible. Aucune fusion lancée.");
            var keep = pair!.Cards.Single(c => c.Id == choice.Keep);
            var drop = pair.Cards.Single(c => c.Id == choice.Archive);
            Require(!Ids(drop).Except(Ids(keep)).Any() ||
                library.GetItemById<BoxSet>(keep.Id)?.ProviderIds.GetValueOrDefault("Tmdb") == keep.Tmdb,
                "Identifiant TMDb non synchronisé. Aucune fusion lancée.");
        }
        int done = 0;
        foreach (var choice in choices)
        {
            ct.ThrowIfCancellationRequested();
            try { await Merge(choice).ConfigureAwait(false); done++; }
            catch (Exception ex)
            {
                string detail = ex is ReviewException ? ex.Message : "Contrôlez la dernière sauvegarde.";
                throw new ReviewException($"Lot interrompu après {done} fusion(s) vérifiée(s) sur {choices.Length}. {detail}");
            }
        }
        return new { Completed = done };
    }
}
