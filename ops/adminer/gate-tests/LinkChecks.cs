using System.Runtime.CompilerServices;

static class LinkChecks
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
            catch (LinkProblem ex) when (ex.Status == status) { passed++; return; }
            throw new InvalidOperationException($"Expected {status} for {assertion}");
        }
        static LinkChange Edit(ProjectLink link) =>
            new(link.Id, link.Version, link.Kind, link.Name, link.Url);

        var actor = Guid.NewGuid();
        var colleague = Guid.NewGuid();
        var grants = new Grants(file);
        ProjectLink Save(LinkChange change) => grants.SaveLink("dev", change, actor);
        var site = new LinkChange(null, 0, "frontend", "Forside", "https://app.example.org/hold/A");
        Reject(400, () => Save(site with { Kind = "unknown" }));
        Reject(400, () => Save(site with { Name = new string('a', 81) }));
        Reject(400, () => Save(site with { Version = 1 }));
        Reject(400, () => Save(site with { Id = Guid.Empty }));
        Reject(400, () => grants.SaveLink("dev", site, Guid.Empty));
        foreach (var kind in new[] { "frontend", "api" })
        foreach (var url in new[]
        {
            "", "/relative", "https:///path", "https://app.example.org/a b", "ftp://app.example.org/path", "mailto:team@example.org",
            "https://user@app.example.org/", "http://user:example@app.example.org/path",
            "https://app.example.org/?token=test", "https://app.example.org/path?q=1&access_token=test",
            "https://app.example.org/path#API_KEY=test", "https://app.example.org/?pass%77ord=test"
        })
            Reject(400, () => Save(site with { Kind = kind, Url = url }));
        Check(grants.Links("dev").Count == 0);

        // A URL is unique only within a particular database and link kind.
        grants.Update(new("dev", colleague, true, "edit"), actor);
        var front = Save(site);
        Check(front.Id != Guid.Empty && front.Version > 0 && front.Kind == "frontend");
        Check(front.Url == site.Url && front.Name == site.Name);
        Reject(400, () => Save(site with { Name = "Dublet" }));
        var api = Save(site with { Kind = "api", Name = null });
        var prod = grants.SaveLink("prod", site, actor);
        Check(api.Id != front.Id && api.Url == front.Url && api.Name == "app.example.org");
        Check(prod.Id != front.Id && prod.Url == front.Url);
        grants = new Grants(file);
        Check(grants.Links("dev").ToHashSet().SetEquals([front, api]));
        Check(grants.Links("prod").Single() == prod && grants.Links("lab-1").Count == 0);

        // Only enrich authorized targets, keeping direct and inherited rights intact.
        Target[] targets = [
            new("dev", "DEV", "test.invalid", 5432, "appdb", "dev"),
            new("prod", "PROD", "test.invalid", 5432, "appdb", "prod")
        ];
        Target[] Visible(Guid user)
        {
            var permissions = grants.Effective(user);
            return grants.WithLinks(targets.Select(t =>
                t.Authorize(false, permissions.GetValueOrDefault(t.Id))).OfType<Target>());
        }
        Check(Visible(Guid.NewGuid()).Length == 0);
        Check(Visible(colleague).Single().Links.SequenceEqual([front, api]));
        var team = grants.SaveTeam(new(null, 0, "Hold A", [colleague], [new("prod", "read")]),
            actor, new HashSet<Guid> { colleague }, targets);
        var visible = Visible(colleague);
        Check(visible.Length == 2 && visible[0].CanEdit && visible[0].Links.SequenceEqual([front, api]));
        Check(!visible[1].CanEdit && visible[1].Links.Single() == prod);
        grants.DeleteTeam(team.Id, team.Version, actor);
        Check(Visible(colleague).Single().Id == "dev");

        Reject(404, () => grants.SaveLink("prod", Edit(front) with { Name = "Forkert miljø" }, actor));
        Reject(404, () => grants.RemoveLink("prod", front.Id, front.Version, actor));
        Reject(400, () => Save(Edit(api) with { Kind = "frontend" }));
        Check(grants.Links("dev").ToHashSet().SetEquals([front, api]));

        const string endpoint = "http://api.example.org:8080/v1/status";
        var updated = grants.SaveLink("dev", Edit(api) with { Name = "Drift", Url = endpoint }, colleague);
        Check(updated.Id == api.Id && updated.Version > api.Version && updated.Url == endpoint && updated.Name == "Drift");
        Reject(409, () => Save(Edit(api)));
        Reject(409, () => grants.RemoveLink("dev", api.Id, api.Version, actor));
        Check(new Grants(file).Links("dev").ToHashSet().SetEquals([front, updated]));
        grants.RemoveLink("dev", updated.Id, updated.Version, actor);
        Reject(404, () => Save(Edit(updated)));
        Reject(404, () => grants.RemoveLink("dev", updated.Id, updated.Version, actor));
        Check(new Grants(file).Links("dev").Single() == front && grants.Links("prod").Single() == prod);
        Check(grants.Effective(colleague)["dev"] == "edit" && grants.List().Count == 1);

        // Each spelling must be accepted independently, normalized, and checked for duplicates.
        var github = new LinkChange(null, 0, "github", "", "Ejer/Repo");
        foreach (var url in new[]
        {
            "Ejer/Repo", "github.com/Ejer/Repo", "http://github.com/Ejer/Repo.git",
            "https://github.com/Ejer/Repo", "Ejer/Repo.git"
        })
        {
            var repo = Save(github with { Url = url });
            Check(repo.Url == "https://github.com/Ejer/Repo" && repo.Name == "Ejer/Repo");
            Reject(400, () => Save(github with { Url = "https://github.com/eJeR/rEpO.git" }));
            grants.RemoveLink("dev", repo.Id, repo.Version, actor);
        }
        foreach (var url in new[]
        {
            "Ejer", "Ejer/Repo/issues", "https://github.com/Ejer/Repo/tree/main",
            "https://other.example.org/Ejer/Repo", "https://user@github.com/Ejer/Repo",
            "https://github.com/Ejer/Repo?token=test"
        })
            Reject(400, () => Save(github with { Url = url }));
        Check(grants.Links("dev").Single() == front);
        return passed;
    }
}
