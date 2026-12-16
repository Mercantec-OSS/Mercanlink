using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;

sealed class ProjectChecks
{
    readonly Guid admin = Guid.NewGuid(), alice = Guid.NewGuid(), bob = Guid.NewGuid();
    readonly Target[] targets = [
        new("dev", "DEV", "test.invalid", 20543, "appdb", "dev"),
        new("prod", "PROD", "test.invalid", 20544, "appdb", "prod"),
        new("lab-1", "Lab", "test.invalid", 20434, "lab_one", "lab")
    ];
    int passed;
    void Check(bool ok, [CallerArgumentExpression(nameof(ok))] string? assertion = null)
    {
        if (!ok) throw new InvalidOperationException($"Failed: {assertion}");
        passed++;
    }

    void Reject(int status, Action action, [CallerArgumentExpression(nameof(action))] string? assertion = null)
    {
        try { action(); }
        catch (ProjectProblem ex) when (ex.Status == status) { passed++; return; }
        throw new InvalidOperationException($"Expected {status} for {assertion}");
    }

    static ProjectChange Edit(Project p) => new(p.Id, p.Name, p.Version, p.Description,
        p.Teams.Select(t => t.Id).ToArray(), p.DatabaseIds, p.Access,
        p.Links.Select(l => new LinkChange(l.Id, l.Version, l.Kind, l.Name, l.Url)).ToArray());

    public static int Run(string folder)
    {
        var tests = new ProjectChecks();
        tests.Access(Path.Combine(folder, "projects.db"));
        tests.Migration(Path.Combine(folder, "legacy-links.db"));
        return tests.passed;
    }

    void Access(string file)
    {
        var grants = new Grants(file);
        var guest = Guid.NewGuid();
        var observer = Guid.NewGuid();
        var users = new HashSet<Guid> { admin, alice, bob, observer };
        var a = grants.SaveTeam(new(null, 0, "A", [alice, admin], [new("dev", "read")]), admin, users, targets);
        var b = grants.SaveTeam(new(null, 0, "B", [bob], []), admin, users, targets);
        var c = grants.SaveTeam(new(null, 0, "C", [observer], []), admin, users, targets);
        grants.Update(new("prod", alice, true, "edit"), admin);
        grants.Update(new("prod", guest, true, "read"), admin);
        Project Save(ProjectChange change) => grants.SaveProject(change, admin, targets);
        List<Project> Visible(Guid user)
        {
            var permissions = grants.Effective(user);
            return grants.Projects(user, false, targets.Select(t =>
                t.Authorize(false, permissions.GetValueOrDefault(t.Id))).OfType<Target>().ToArray());
        }

        var blank = new ProjectChange(null, " Projekt ", 0, null, [], [], [], []);
        Reject(400, () => Save(blank with { Name = " " }));
        Reject(400, () => Save(blank with { Name = new string('x', 81) }));
        Reject(400, () => Save(blank with { Description = new string('x', 1001) }));
        Reject(400, () => Save(blank with { TeamIds = [a.Id, a.Id] }));
        Reject(400, () => Save(blank with { TeamIds = [Guid.NewGuid()] }));
        Reject(400, () => Save(blank with { DatabaseIds = ["dev", "dev"] }));
        Reject(400, () => Save(blank with { DatabaseIds = ["lab-2"] }));
        var draft = Save(blank);
        Check(draft.Name == "Projekt" && draft.Description == "" && draft.Id != Guid.Empty);
        Check(Visible(alice).Count == 0 && grants.Projects(admin, true, []).Count == 1);
        Reject(400, () => Save(blank with { Name = "PROJEKT" }));

        var request = Edit(draft) with {
            Description = "Drift og udvikling", TeamIds = [a.Id, b.Id, c.Id], DatabaseIds = ["dev", "prod", "lab-1"],
            Access = [new(a.Id, "dev", "edit"), new(a.Id, "prod", "read"), new(b.Id, "lab-1", "edit")],
            Links = [new(null, 0, "github", null, "School/Demo")]
        };
        Reject(400, () => Save(request with { TeamIds = [a.Id] }));
        Reject(400, () => Save(request with { DatabaseIds = ["dev", "prod"] }));
        Reject(400, () => Save(request with { Access = [new(a.Id, "dev", "owner")] }));
        Reject(400, () => Save(request with { Access = [new(a.Id, "dev", "edit"), new(a.Id, "dev", "read")] }));
        Check(grants.Effective(alice)["dev"] == "read" && grants.Effective(bob).Count == 0);
        var shared = Save(request);
        Check(shared.Id == draft.Id && shared.Version > draft.Version);
        Reject(409, () => Save(request));
        Reject(409, () => grants.DeleteProject(draft.Id, draft.Version, admin));
        grants = new Grants(file);
        var all = grants.Projects(admin, true, []).Single();
        Check(all.Description == request.Description && all.Teams.Length == 3 && all.DatabaseIds.Length == 3);
        Check(all.Access.ToHashSet().SetEquals(request.Access));

        // Project rights combine with personal and team grants, never replacing them.
        var sources = new Dictionary<string, List<TeamSource>>();
        var access = grants.Effective(alice, sources: sources);
        Check(access.Count == 2 && access["dev"] == "edit" && access["prod"] == "edit");
        Check(sources["dev"].Contains(new("A", "read")) && sources["dev"].Contains(new("A", "edit", shared.Name)));
        Check(grants.List(alice).Count == 1 && grants.List(alice)[(alice, "prod")] == "edit");
        var mine = Visible(alice).Single();
        Check(mine.Teams.Single().Id == a.Id && mine.DatabaseIds.ToHashSet().SetEquals(["dev", "prod"]));
        Check(mine.Access.Length == 2 && mine.Access.All(x => x.TeamId == a.Id && x.DatabaseId != "lab-1"));
        Check(grants.Projects(alice, false, [targets[1]]).Single().Access.Single() == new ProjectAccess(a.Id, "prod", "read"));
        var teamOnly = Visible(observer).Single();
        Check(teamOnly.Teams.Single().Id == c.Id && teamOnly.DatabaseIds.Length == 0 && teamOnly.Access.Length == 0);
        var dbOnly = Visible(guest).Single();
        Check(dbOnly.Teams.Length == 0 && dbOnly.DatabaseIds.Single() == "prod" && dbOnly.Access.Length == 0);
        Check(teamOnly.Links.Single() == shared.Links.Single() && dbOnly.Links.Single() == shared.Links.Single());
        Check(Visible(Guid.NewGuid()).Count == 0);
        Check(grants.Effective(admin, true)["dev"] == "edit" && Visible(admin).Count == 0);

        // An unavailable booking can be retained or restricted, never newly granted or upgraded.
        Project Offline(ProjectChange change) => grants.SaveProject(change, admin, targets[..2]);
        var retained = Offline(Edit(all) with { Name = "Opdateret" });
        Check(grants.Effective(bob)["lab-1"] == "edit");
        Reject(400, () => Offline(Edit(retained) with { Access = [new(c.Id, "lab-1", "read")] }));
        var reduced = Offline(Edit(retained) with { Access = [new(b.Id, "lab-1", "read")] });
        Reject(400, () => Offline(Edit(reduced) with { Access = [new(b.Id, "lab-1", "edit")] }));
        Check(grants.Effective(bob)["lab-1"] == "read");
        Check(grants.Effective(alice)["dev"] == "read" && grants.Effective(alice)["prod"] == "edit");

        // Removing the team invalidates stale project forms as well as that team's access.
        grants.DeleteTeam(b.Id, b.Version, admin);
        Check(grants.Effective(bob).Count == 0 && Visible(bob).Count == 0);
        var current = grants.Projects(admin, true, []).Single();
        Check(current.Version > reduced.Version && current.Teams.All(t => t.Id != b.Id) && current.Access.Length == 0);
        Reject(409, () => Save(Edit(reduced)));
        var last = Offline(Edit(current) with { Access = [new(a.Id, "dev", "edit")], DatabaseIds = ["dev", "prod"] });
        Reject(400, () => Offline(Edit(last) with { DatabaseIds = ["dev", "prod", "lab-1"] }));
        Check(grants.Effective(alice)["dev"] == "edit");
        grants.DeleteProject(last.Id, last.Version, admin);
        Reject(404, () => Save(Edit(last)));
        Reject(404, () => grants.DeleteProject(last.Id, last.Version, admin));
        Check(new Grants(file).Projects(admin, true, targets).Count == 0 && grants.Teams().Count == 2);
        Check(grants.Effective(alice)["dev"] == "read" && grants.Effective(guest)["prod"] == "read");
    }

    void Migration(string file)
    {
        var grants = new Grants(file);
        var users = new HashSet<Guid> { alice, bob };
        var ml = grants.SaveTeam(new(null, 0, "Mercanlink", [alice],
            [new("dev", "edit"), new("prod", "read"), new("lab-1", "read")]), admin, users, targets);
        var other = grants.SaveTeam(new(null, 0, "Andet", [bob], [new("dev", "read")]), admin, users, targets);
        grants.Update(new("prod", bob, true, "edit"), admin);
        var before = grants.Effective(alice);
        var connection = new SqliteConnectionStringBuilder { DataSource = file }.ToString();
        using (var db = new SqliteConnection(connection))
        {
            db.Open();
            using var seed = db.CreateCommand();
            seed.CommandText = """
                CREATE TABLE project_links(
                    id TEXT PRIMARY KEY, db_id TEXT NOT NULL, version INTEGER NOT NULL CHECK(version>0),
                    kind TEXT NOT NULL CHECK(kind IN ('frontend','api','github')),
                    name TEXT NOT NULL, url TEXT NOT NULL, url_key TEXT NOT NULL,
                    actor TEXT NOT NULL, at_utc TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    UNIQUE(db_id,kind,url_key));
                INSERT INTO project_links(id,db_id,version,kind,name,url,url_key,actor) VALUES
                    ($a,'dev',3,'frontend','Web','https://example.org/','https://example.org/',$actor),
                    ($b,'prod',1,'frontend','Prod','https://example.org/','https://example.org/',$actor),
                    ($c,'prod',4,'api','API','https://example.org/api','https://example.org/api',$actor),
                    ($d,'lab-1',1,'frontend','Lab','https://example.org/','https://example.org/',$actor),
                    ($e,'demo',1,'frontend','Demo','https://example.org/','https://example.org/',$actor);
                """;
            foreach (var key in new[] { "$a", "$b", "$c", "$d", "$e" })
                seed.Parameters.AddWithValue(key, Guid.NewGuid().ToString());
            seed.Parameters.AddWithValue("$actor", admin.ToString());
            seed.ExecuteNonQuery();
        }

        grants = new Grants(file);
        var projects = grants.Projects(admin, true, []);
        var merged = projects.Single(p => p.Name == "Mercanlink");
        Check(projects.Count == 3 && merged.DatabaseIds.ToHashSet().SetEquals(["dev", "prod"]));
        Check(merged.Links.Length == 2 && merged.Links.Single(l => l.Kind == "api").Version == 4);
        Check(merged.Teams.Single().Id == ml.Id);
        Check(merged.Access.ToHashSet().SetEquals([new(ml.Id, "dev", "edit"), new(ml.Id, "prod", "read")]));
        var isolated = projects.Where(p => p.Id != merged.Id).ToArray();
        Check(isolated.Select(p => p.DatabaseIds.Single()).ToHashSet().SetEquals(["lab-1", "demo"]));
        Check(isolated.All(p => p.Links.Length == 1 && p.Access.Length == 0 && p.Teams.Length == 0));
        var updated = grants.Teams().Single(t => t.Id == ml.Id);
        Check(updated.Version == ml.Version + 1 && updated.Databases.Single() == new TeamDatabase("lab-1", "read"));
        var unchanged = grants.Teams().Single(t => t.Id == other.Id);
        Check(unchanged.Version == other.Version && unchanged.Databases.SequenceEqual(other.Databases));
        Check(grants.Effective(alice).ToHashSet().SetEquals(before));
        Check(grants.List().Single().Key == (bob, "prod") && grants.Effective(bob)["prod"] == "edit");
        var restarted = new Grants(file);
        Check(restarted.Projects(admin, true, []).Count == 3 && restarted.Teams().Single(t => t.Id == ml.Id).Version == updated.Version);
        using var archive = new SqliteConnection(connection);
        archive.Open();
        using var count = archive.CreateCommand();
        count.CommandText = "SELECT count(*) FROM legacy_project_links";
        Check((long)count.ExecuteScalar()! == 5);
    }
}
