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
            catch (ProjectProblem ex) when (ex.Status == status) { passed++; return; }
            throw new InvalidOperationException($"Expected {status} for {assertion}");
        }
        static LinkChange Edit(ProjectLink link) =>
            new(link.Id, link.Version, link.Kind, link.Name, link.Url);

        var actor = Guid.NewGuid();
        var grants = new Grants(file);
        var empty = new ProjectChange(null, "Projekt A", 0, null, [], [], [], []);
        Project Save(params LinkChange[] links) => grants.SaveProject(empty with { Links = links }, actor, []);
        Project Update(Project project, params LinkChange[] links) =>
            grants.SaveProject(empty with { Id = project.Id, Version = project.Version, Name = project.Name, Links = links }, actor, []);
        Project Read(Guid id) => grants.Projects(actor, true, []).Single(p => p.Id == id);
        var site = new LinkChange(null, 0, "frontend", "Forside", "https://app.example.org/hold/A");
        Reject(400, () => Save(site with { Kind = "unknown" }));
        Reject(400, () => Save(site with { Name = new string('a', 81) }));
        Reject(400, () => Save(site with { Version = 1 }));
        Reject(400, () => Save(site with { Id = Guid.Empty }));
        foreach (var kind in new[] { "frontend", "api" })
        foreach (var url in new[]
        {
            "", "/relative", "https:///path", "https://app.example.org/a b", "ftp://app.example.org/path", "mailto:team@example.org",
            "https://user@app.example.org/", "http://user:example@app.example.org/path",
            "https://app.example.org/?token=test", "https://app.example.org/path?q=1&access_token=test",
            "https://app.example.org/path#API_KEY=test", "https://app.example.org/?pass%77ord=test"
        })
            Reject(400, () => Save(site with { Kind = kind, Url = url }));
        Check(grants.Projects(actor, true, []).Count == 0);

        // A URL is unique only within a particular project and link kind.
        var original = Save(site);
        var front = original.Links.Single();
        Check(front.Id != Guid.Empty && front.Version > 0 && front.Kind == "frontend");
        Check(front.Url == site.Url && front.Name == site.Name);
        Reject(400, () => Update(original, Edit(front), site with { Name = "Dublet" }));
        Reject(400, () => Update(original, Edit(front), Edit(front)));
        var both = Update(original, Edit(front), site with { Kind = "api", Name = null });
        var api = both.Links.Single(l => l.Kind == "api");
        var other = grants.SaveProject(empty with { Name = "Projekt B", Links = [site] }, actor, []);
        Check(api.Id != front.Id && api.Url == front.Url && api.Name == "app.example.org");
        Check(other.Links.Single().Id != front.Id && other.Links.Single().Url == front.Url);
        grants = new Grants(file);
        Check(Read(both.Id).Links.ToHashSet().SetEquals([front, api]));
        Reject(404, () => Update(other, Edit(front)));
        Reject(400, () => Update(both, Edit(front), Edit(api) with { Kind = "frontend" }));
        Check(Read(both.Id).Version == both.Version && Read(other.Id).Version == other.Version);

        const string endpoint = "http://api.example.org:8080/v1/status";
        var changed = Update(both, Edit(front), Edit(api) with { Name = "Drift", Url = endpoint });
        var updated = changed.Links.Single(l => l.Id == api.Id);
        Check(updated.Id == api.Id && updated.Version > api.Version && updated.Url == endpoint && updated.Name == "Drift");
        Reject(409, () => Update(changed, Edit(front), Edit(api)));
        Check(Read(both.Id).Links.ToHashSet().SetEquals([front, updated]));
        var removed = Update(changed, Edit(front));
        Check(Read(removed.Id).Links.Single() == front && Read(other.Id).Links.Single() == other.Links.Single());
        Reject(404, () => Update(removed, Edit(updated)));
        grants.DeleteProject(removed.Id, removed.Version, actor);
        grants.DeleteProject(other.Id, other.Version, actor);

        // Each spelling must be accepted independently, normalized, and checked for duplicates.
        var github = new LinkChange(null, 0, "github", "", "Ejer/Repo");
        foreach (var url in new[]
        {
            "Ejer/Repo", "github.com/Ejer/Repo", "http://github.com/Ejer/Repo.git",
            "https://github.com/Ejer/Repo", "Ejer/Repo.git"
        })
        {
            var project = Save(github with { Url = url });
            var repo = project.Links.Single();
            Check(repo.Url == "https://github.com/Ejer/Repo" && repo.Name == "Ejer/Repo");
            Reject(400, () => Update(project, Edit(repo), github with { Url = "https://github.com/eJeR/rEpO.git" }));
            grants.DeleteProject(project.Id, project.Version, actor);
        }
        foreach (var url in new[]
        {
            "Ejer", "Ejer/Repo/issues", "https://github.com/Ejer/Repo/tree/main",
            "https://other.example.org/Ejer/Repo", "https://user@github.com/Ejer/Repo",
            "https://github.com/Ejer/Repo?token=test"
        })
            Reject(400, () => Save(github with { Url = url }));
        Check(grants.Projects(actor, true, []).Count == 0);
        return passed;
    }
}
