using MediaBrowser.Controller.Entities.Movies;

namespace Jellyfin.Plugin.CollectionsAudit;

internal sealed partial class AuditService
{
    private (BoxSet Box, Card Card) CheckEmpty(EmptyChoice choice)
    {
        var box = library.GetItemById<BoxSet>(choice.Id) ??
            throw new ReviewException("Fiche absente. Relancez l’analyse.");
        var card = Read(box, true);
        Require(card.Block == null && card.Members.Length == 0 && card.Stamp == choice.Stamp,
            "Une collection contient des liens, a changé ou est protégée. Relancez l’analyse.");
        return (box, card);
    }

    private static void CompareFolders(string original, string copy)
    {
        var files = Files(original);
        Require(files.Length == Files(copy).Length &&
            files.All(f => ImageHash(f) == ImageHash(Path.Combine(copy, Path.GetFileName(f)))),
            "Le dossier a changé depuis la sauvegarde.");
    }

    internal async Task<object> ArchiveEmpty(EmptyChoice[] choices, CancellationToken ct)
    {
        EnsureIdle();
        Require(choices.Length > 0 && choices.All(c => c != null && c.Id != Guid.Empty)
            && choices.Select(c => c.Id).Distinct().Count() == choices.Length, "Sélection vide ou répétée.");
        var current = All().Select(b => b.Id).ToHashSet();
        var pending = History().Where(s => s.Status == "En cours").ToArray();
        foreach (var choice in choices)
        {
            ct.ThrowIfCancellationRequested();
            Require(current.Contains(choice.Id) && !pending.Any(s => s.Archive == choice.Id || s.Keep == choice.Id),
                "Une fiche est indisponible ou en cours de restauration.");
            CheckEmpty(choice);
        }

        Directory.CreateDirectory(Vault);
        Require(Plain(Vault), "Sauvegarde inaccessible.");
        var staged = new List<(EmptyChoice Choice, string Path, Snapshot State)>();
        foreach (var choice in choices)
        {
            ct.ThrowIfCancellationRequested();
            var (box, card) = CheckEmpty(choice);
            var state = new Snapshot(Guid.NewGuid(), DateTime.UtcNow, card.Name, card.Tmdb, Guid.Empty,
                card.Id, Path.GetFileName(box.Path), [], [], [], "En cours", true);
            Copy(box.Path, Path.Combine(Location(state.Id), "duplicate"));
            staged.Add((choice, box.Path, state));
        }
        foreach (var item in staged)
        {
            ct.ThrowIfCancellationRequested();
            Require(CheckEmpty(item.Choice).Box.Path == item.Path, "Emplacement modifié.");
        }

        // A refresh can rewrite a sibling XML. Refresh only after all moves.
        var moved = new List<(string Original, string Archive, Snapshot State)>();
        try
        {
            foreach (var item in staged)
            {
                ct.ThrowIfCancellationRequested();
                EnsureIdle();
                var dir = Location(item.State.Id);
                var archived = Path.Combine(dir, "archive");
                Require(CheckEmpty(item.Choice).Box.Path == item.Path, "Fiche modifiée.");
                Save(item.State);
                Directory.Move(item.Path, archived);
                moved.Add((item.Path, archived, item.State));
                CompareFolders(archived, Path.Combine(dir, "duplicate"));
            }
        }
        catch
        {
            foreach (var item in moved.AsEnumerable().Reverse())
            {
                if (Directory.Exists(item.Original) || !Directory.Exists(item.Archive)) continue;
                Directory.Move(item.Archive, item.Original);
                Save(item.State with { Status = "Restaurée" });
            }
            throw;
        }

        await Refresh().ConfigureAwait(false);
        var remaining = All().Select(b => b.Id).ToHashSet();
        foreach (var item in moved)
        {
            Require(!remaining.Contains(item.State.Archive), "Réindexation incomplète. Vérifiez les sauvegardes.");
            Save(item.State with { Status = "Vide archivée" });
        }
        return new { Completed = moved.Count };
    }

    private async Task<object> RestoreEmpty(Snapshot s)
    {
        EnsureIdle();
        Require(s.Original == Path.GetFileName(s.Original) && s.Original.EndsWith("[boxset]", StringComparison.OrdinalIgnoreCase)
            && s.Keep == Guid.Empty && s.Archive != Guid.Empty && Directory.Exists(Root) && Plain(Root),
            "Emplacement de restauration invalide.");
        string dest = Path.Combine(Root, s.Original);
        string dir = Location(s.Id);
        var archived = Path.Combine(dir, "archive");
        if (Directory.Exists(archived))
        {
            Require(!Directory.Exists(dest) && !File.Exists(dest), "Une fiche occupe déjà cet emplacement.");
            CompareFolders(archived, Path.Combine(dir, "duplicate"));
            Directory.Move(archived, dest);
        }
        else
        {
            Require(Directory.Exists(dest), "Dossier archivé introuvable.");
            CompareFolders(dest, Path.Combine(dir, "duplicate"));
        }
        await Refresh().ConfigureAwait(false);
        var restored = All().SingleOrDefault(b => b.Path == dest);
        Require(restored != null && restored.Id == s.Archive && Read(restored, true).Block == null,
            "Vérifiez la fiche restaurée et son indexation.");
        Save(s with { Status = "Restaurée" });
        return new { Success = true };
    }
}
