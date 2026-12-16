using System.Runtime.CompilerServices;

static class TeamChecks
{
    public static int Run(string file)
    {
        int passed = 0;
        void Check(bool ok, [CallerArgumentExpression(nameof(ok))] string? assertion = null)
        {
            if (!ok) throw new InvalidOperationException($"Failed: {assertion}");
            passed++;
        }
        void Reject(int status, Action action, [CallerArgumentExpression(nameof(action))] string? assertion = null)
        {
            try { action(); }
            catch (TeamProblem ex) when (ex.Status == status) { passed++; return; }
            throw new InvalidOperationException($"Expected {status} for {assertion}");
        }
        static TeamChange Edit(Team team) =>
            new(team.Id, team.Version, team.Name, team.MemberIds, team.Databases);

        var admin = Guid.NewGuid();
        var otherAdmin = Guid.NewGuid();
        var alice = Guid.NewGuid();
        var bob = Guid.NewGuid();
        var users = new HashSet<Guid> { admin, otherAdmin, alice, bob };
        Target[] targets = [
            new("dev", "DEV", "test.invalid", 5432, "appdb", "dev"),
            new("prod", "PROD", "test.invalid", 5432, "appdb", "prod"),
            new("lab-1", "Lab", "test.invalid", 5432, "lab_one", "lab")
        ];
        var grants = new Grants(file);
        Team Save(TeamChange change) => grants.SaveTeam(change, admin, users, targets);
        var initial = new TeamChange(null, 0, "Hold A", [alice, bob],
            [new("dev", "read"), new("prod", "edit"), new("lab-1", "read")]);
        Reject(400, () => Save(initial with { Name = "  " }));
        Reject(400, () => Save(initial with { Name = new string('a', 81) }));
        Reject(400, () => Save(initial with { Version = 1 }));
        Reject(400, () => Save(initial with { MemberIds = [Guid.Empty] }));
        Reject(400, () => Save(initial with { MemberIds = [alice, Guid.NewGuid()] }));
        Reject(400, () => Save(initial with { MemberIds = [alice, alice] }));
        Reject(400, () => Save(initial with { Databases = [new("lab-9", "edit")] }));
        Reject(400, () => Save(initial with { Databases = [new("prod", "owner")] }));
        Reject(400, () => Save(initial with { Databases = [new("dev", "read"), new("dev", "edit")] }));
        Check(grants.Teams().Count == 0 && grants.Effective(alice).Count == 0);

        // Union across two teams and direct invitations. Removing one source reveals the next.
        grants.Update(new("prod", alice, true, "read"), admin);
        grants.Update(new("dev", bob, true, "edit"), admin);
        var a = Save(initial);
        var b = Save(new(null, 0, "Hold B", [alice], [new("prod", "read"), new("lab-1", "edit")]));
        Reject(400, () => Save(initial with { Name = " hold a " }));
        Reject(400, () => Save(Edit(b) with { Name = "HOLD A" }));
        grants = new Grants(file);
        Check(a.Id != Guid.Empty && a.Id != b.Id && grants.Teams().Count == 2);
        var saved = grants.Teams().Single(t => t.Id == a.Id);
        Check(saved.Version == a.Version && saved.Name == "Hold A");
        Check(saved.MemberIds.ToHashSet().SetEquals(initial.MemberIds));
        Check(saved.Databases.ToHashSet().SetEquals(initial.Databases));
        Check(grants.List().Count == 2 && grants.List(alice)[(alice, "prod")] == "read");
        Check(grants.Effective(otherAdmin).Count == 0);
        var sources = new Dictionary<string, List<TeamSource>>();
        var access = grants.Effective(alice, sources: sources);
        Check(access.Count == 3 && access["prod"] == "edit" && access["lab-1"] == "edit" && access["dev"] == "read");
        Check(sources["prod"].Count == 2 && sources["prod"].Contains(new("Hold A","edit"))
            && sources["prod"].Contains(new("Hold B","read")));
        Check(sources["dev"].Single() == new TeamSource("Hold A","read"));
        Check(grants.Effective(bob)["dev"] == "edit" && grants.Effective(bob)["lab-1"] == "read");
        grants.Update(new("dev", bob, false), admin);
        Check(grants.Effective(bob)["dev"] == "read");

        // A second administrator editing a stale copy cannot overwrite or delete the current one.
        var updated = Save(Edit(a) with { Name = "Hold Æ", MemberIds = [alice], Databases = [new("lab-1", "read")] });
        Check(updated.Id == a.Id && updated.Version > a.Version);
        Reject(409, () => grants.SaveTeam(Edit(a), otherAdmin, users, targets));
        Reject(409, () => grants.DeleteTeam(a.Id, a.Version, otherAdmin));
        Check(grants.Teams().Single(t => t.Id == a.Id).Name == "Hold Æ");
        Check(grants.Effective(bob).Count == 0 && !grants.Effective(alice).ContainsKey("dev"));
        Check(grants.Effective(alice)["prod"] == "read" && grants.Effective(alice)["lab-1"] == "edit");
        grants.DeleteTeam(b.Id, b.Version, admin);
        Check(grants.Effective(alice)["lab-1"] == "read");
        Reject(404, () => Save(Edit(b)));
        Reject(404, () => grants.DeleteTeam(b.Id, b.Version, admin));
        grants.DeleteTeam(updated.Id, updated.Version, admin);
        Check(grants.Teams().Count == 0);
        sources.Clear();
        var directOnly = grants.Effective(alice, sources: sources);
        Check(sources.Count == 0 && directOnly.Count == 1 && directOnly["prod"] == "read");

        // A directory or catalogue entry can disappear while a team still refers to it.
        var archived = Save(initial with { Name = "Lab" });
        users.Remove(bob);
        targets = targets.Where(t => t.Id != "lab-1").ToArray();
        var retained = Save(Edit(archived) with { Name = "Lab 2" });
        Check(retained.MemberIds.Contains(bob) && retained.Databases.Contains(new TeamDatabase("lab-1", "read")));
        Reject(400, () => Save(Edit(retained) with { Databases = [new("lab-1", "edit")] }));
        Check(grants.Teams().Single().Version == retained.Version);
        var reduced = Save(Edit(retained) with { MemberIds = [alice], Databases = [new("dev", "read")] });
        Check(grants.Effective(bob).Count == 0 && !grants.Effective(alice).ContainsKey("lab-1"));
        Reject(400, () => Save(Edit(reduced) with { MemberIds = [bob] }));
        Reject(400, () => Save(Edit(reduced) with { Databases = [new("lab-1", "read")] }));
        grants.DeleteTeam(reduced.Id, reduced.Version, admin);

        // A self-assigned membership cannot carry edit access past loss of the Auth role.
        grants.Update(new("prod", admin, true, "read"), otherAdmin);
        var own = Save(new(null, 0, "Admin", [admin, alice], [new("prod", "edit")]));
        Check(grants.Effective(admin, true)["prod"] == "edit");
        Check(grants.Effective(admin, false, sources)["prod"] == "read" && sources.Count == 0);
        Check(grants.Effective(alice)["prod"] == "edit");
        grants.SaveTeam(Edit(own) with { Name = "Admin 2" }, otherAdmin, users, targets);
        Check(new Grants(file).Effective(admin, false)["prod"] == "read");
        grants.Update(new("prod", admin, false), otherAdmin);
        Check(!grants.Effective(admin, false).ContainsKey("prod"));

        var empty = Save(new(null, 0, "  Nyt hold  ", [], []));
        Check(empty.Name == "Nyt hold" && empty.MemberIds.Length == 0 && empty.Databases.Length == 0);
        var populated = Save(Edit(empty) with { MemberIds = [alice], Databases = [new("dev", "edit")] });
        Check(grants.Effective(alice)["dev"] == "edit");
        Save(Edit(populated) with { MemberIds = [], Databases = [] });
        Check(!grants.Effective(alice).ContainsKey("dev"));
        return passed;
    }
}
