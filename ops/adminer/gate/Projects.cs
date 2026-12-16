using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

record Project(Guid Id, string Name, int Version, string Description, ProjectTeam[] Teams,
    string[] DatabaseIds, ProjectAccess[] Access, ProjectLink[] Links);
record ProjectTeam(Guid Id, string Name);
record ProjectAccess(Guid TeamId, string DatabaseId, string AccessLevel);
record ProjectChange(Guid? Id, string Name, [property:JsonRequired] int Version, string? Description,
    Guid[] TeamIds, string[] DatabaseIds, ProjectAccess[] Access, LinkChange[] Links);
sealed class ProjectProblem(string message, int status = 400) : Exception(message)
{
    public int Status => status;
}

sealed partial class Grants
{
    private const string ProjectSchema = """
        CREATE TABLE IF NOT EXISTS projects(
            id TEXT PRIMARY KEY, name TEXT NOT NULL, name_key TEXT NOT NULL UNIQUE,
            version INTEGER NOT NULL CHECK(version > 0), description TEXT NOT NULL DEFAULT ''
        );
        CREATE TABLE IF NOT EXISTS project_teams(
            project_id TEXT NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
            team_id TEXT NOT NULL REFERENCES teams(id) ON DELETE CASCADE,
            PRIMARY KEY(project_id,team_id)
        );
        CREATE INDEX IF NOT EXISTS project_team ON project_teams(team_id,project_id);
        CREATE TABLE IF NOT EXISTS project_databases(
            project_id TEXT NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
            db_id TEXT NOT NULL, PRIMARY KEY(project_id,db_id)
        );
        CREATE INDEX IF NOT EXISTS project_database ON project_databases(db_id,project_id);
        CREATE TABLE IF NOT EXISTS project_access(
            project_id TEXT NOT NULL, team_id TEXT NOT NULL, db_id TEXT NOT NULL,
            access_level TEXT NOT NULL CHECK(access_level IN ('read','edit')),
            PRIMARY KEY(project_id,team_id,db_id),
            FOREIGN KEY(project_id,team_id) REFERENCES project_teams(project_id,team_id) ON DELETE CASCADE,
            FOREIGN KEY(project_id,db_id) REFERENCES project_databases(project_id,db_id) ON DELETE CASCADE
        );
        CREATE INDEX IF NOT EXISTS project_access_team ON project_access(team_id,db_id);
        CREATE TABLE IF NOT EXISTS project_urls(
            id TEXT PRIMARY KEY, project_id TEXT NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
            version INTEGER NOT NULL CHECK(version > 0),
            kind TEXT NOT NULL CHECK(kind IN ('api','frontend','github')),
            name TEXT NOT NULL, url TEXT NOT NULL, url_key TEXT NOT NULL,
            UNIQUE(project_id,kind,url_key)
        );
        CREATE TABLE IF NOT EXISTS project_events(
            project_id TEXT NOT NULL, version INTEGER NOT NULL, actor TEXT NOT NULL,
            at_utc TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, snapshot TEXT,
            PRIMARY KEY(project_id,version)
        );
        """;

    public List<Project> Projects(Guid user, bool admin, IReadOnlyList<Target> authorized)
    {
        if (!admin && user == Guid.Empty) return [];
        using var db = Open();
        return ReadProjects(db,null,null,user,admin,authorized);
    }

    // Sharing a project exposes the common description and links. Only the user's
    // own teams, visible databases and their intersection are returned alongside.
    private static List<Project> ReadProjects(SqliteConnection db, SqliteTransaction? tx, Guid? id,
        Guid user, bool admin, IReadOnlyList<Target> authorized)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            WITH my_teams AS (
                SELECT pt.project_id,t.id,t.name FROM project_teams pt JOIN teams t ON t.id=pt.team_id
                WHERE $admin OR EXISTS (SELECT 1 FROM team_members m WHERE m.team_id=t.id
                    AND m.user_id=$user AND m.added_by<>m.user_id)
            ), my_databases AS (
                SELECT project_id,db_id FROM project_databases
                WHERE $admin OR db_id IN (SELECT value FROM json_each($authorized))
            )
            SELECT p.id,p.name,p.version,p.description,
                (SELECT json_group_array(json_object('Id',t.id,'Name',t.name))
                 FROM my_teams t WHERE t.project_id=p.id),
                (SELECT json_group_array(d.db_id) FROM my_databases d WHERE d.project_id=p.id),
                (SELECT json_group_array(json_object('TeamId',a.team_id,'DatabaseId',a.db_id,'AccessLevel',a.access_level))
                 FROM project_access a
                 JOIN my_teams t ON t.project_id=a.project_id AND t.id=a.team_id
                 JOIN my_databases d ON d.project_id=a.project_id AND d.db_id=a.db_id
                 WHERE a.project_id=p.id),
                (SELECT json_group_array(json_object('Id',l.id,'Version',l.version,'Kind',l.kind,'Name',l.name,'Url',l.url))
                 FROM project_urls l WHERE l.project_id=p.id)
            FROM projects p
            WHERE ($id IS NULL OR p.id=$id)
              AND ($admin OR EXISTS (SELECT 1 FROM my_teams t WHERE t.project_id=p.id)
                  OR EXISTS (SELECT 1 FROM project_members m WHERE m.project_id=p.id AND m.user_id=$user)
                  OR EXISTS (SELECT 1 FROM my_databases d WHERE d.project_id=p.id))
            ORDER BY p.name_key
            """;
        q.Parameters.AddWithValue("$id",(object?)id?.ToString() ?? DBNull.Value);
        q.Parameters.AddWithValue("$admin",admin);
        q.Parameters.AddWithValue("$user",user.ToString());
        q.Parameters.AddWithValue("$authorized",JsonSerializer.Serialize(authorized.Select(t => t.Id)));
        using var r = q.ExecuteReader();
        var projects = new List<Project>();
        while (r.Read())
        {
            var teams = JsonSerializer.Deserialize<ProjectTeam[]>(r.GetString(4))!;
            var databases = JsonSerializer.Deserialize<string[]>(r.GetString(5))!;
            var access = JsonSerializer.Deserialize<ProjectAccess[]>(r.GetString(6))!;
            var links = JsonSerializer.Deserialize<ProjectLink[]>(r.GetString(7))!;
            projects.Add(new(Guid.Parse(r.GetString(0)),r.GetString(1),r.GetInt32(2),r.GetString(3),
                teams.OrderBy(t => t.Name,StringComparer.OrdinalIgnoreCase).ToArray(),
                databases.Order(StringComparer.Ordinal).ToArray(),access,
                links.OrderBy(l => l.Kind switch { "frontend" => 0, "api" => 1, _ => 2 })
                    .ThenBy(l => l.Name,StringComparer.OrdinalIgnoreCase).ThenBy(l => l.Url,StringComparer.Ordinal).ToArray()));
        }
        return projects;
    }

    private static Project CurrentProject(SqliteConnection db, SqliteTransaction tx, Guid id, int version)
    {
        var current = ReadProjects(db,tx,id,Guid.Empty,true,[]).SingleOrDefault()
            ?? throw new ProjectProblem("Projektet findes ikke længere.",404);
        if (current.Version != version)
            throw new ProjectProblem("Projektet er ændret af en anden. Hent det igen, før du gemmer.",409);
        return current;
    }

    private static ProjectTeam[] ProjectTeams(SqliteConnection db, SqliteTransaction tx, Guid[] teamIds)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = "SELECT id,name FROM teams WHERE id IN (SELECT value FROM json_each($teams)) ORDER BY name_key";
        q.Parameters.AddWithValue("$teams",JsonSerializer.Serialize(teamIds));
        using var r = q.ExecuteReader();
        var teams = new List<ProjectTeam>();
        while (r.Read()) teams.Add(new(Guid.Parse(r.GetString(0)),r.GetString(1)));
        if (teams.Count != teamIds.Length) throw new ProjectProblem("Vælg hvert eksisterende team én gang.");
        return teams.ToArray();
    }

    private static void CheckProjectAccess(ProjectChange change, Project? previous, IReadOnlyList<Target> targets)
    {
        var catalogue = targets.ToDictionary(t => t.Id);
        var teams = change.TeamIds.ToHashSet();
        var databases = new HashSet<string>();
        var oldIds = previous?.DatabaseIds.ToHashSet() ?? [];
        foreach (var id in change.DatabaseIds)
            if (string.IsNullOrWhiteSpace(id) || !databases.Add(id) || (!catalogue.ContainsKey(id) && !oldIds.Contains(id)))
                throw new ProjectProblem("Vælg hver tilgængelig database én gang.");

        var oldAccess = previous?.Access.ToDictionary(a => (a.TeamId,a.DatabaseId),a => a.AccessLevel);
        var pairs = new HashSet<(Guid,string)>();
        foreach (var access in change.Access)
        {
            if (access == null || !teams.Contains(access.TeamId) || !databases.Contains(access.DatabaseId)
                || !pairs.Add((access.TeamId,access.DatabaseId)) || access.AccessLevel is not ("read" or "edit"))
                throw new ProjectProblem("Vælg ét gyldigt adgangsniveau pr. team og database i projektet.");
            if (!catalogue.TryGetValue(access.DatabaseId,out var target))
            {
                var before = oldAccess?.GetValueOrDefault((access.TeamId,access.DatabaseId));
                if (before == null || before == "read" && access.AccessLevel == "edit")
                    throw new ProjectProblem("Adgangen kan ikke udvides, mens databasen er utilgængelig.");
            }
            else if (access.AccessLevel == "edit" && !target.SupportsEdit)
                throw new ProjectProblem("Databasen tillader kun læsning.");
        }
    }

    private static ProjectLink[] ProjectUrls(LinkChange[] changes, Project? previous)
    {
        var old = previous?.Links.ToDictionary(l => l.Id);
        var ids = new HashSet<Guid>();
        var destinations = new HashSet<(string,string)>();
        var result = new List<ProjectLink>();
        foreach (var change in changes)
        {
            if (change == null || change.Id == Guid.Empty)
                throw new ProjectProblem("Ugyldigt projektlink.");
            ProjectLink? existing = null;
            if (change.Id is Guid id)
            {
                if (!ids.Add(id)) throw new ProjectProblem("Det samme link er angivet flere gange.");
                existing = old?.GetValueOrDefault(id) ?? throw new ProjectProblem("Linket findes ikke i projektet.",404);
                if (change.Version != existing.Version)
                    throw new ProjectProblem("Linket er ændret af en anden. Hent projektet igen.",409);
            }
            ProjectLink link;
            try { link = ValidateLink(change,existing); }
            catch (LinkProblem e) { throw new ProjectProblem(e.Message,e.Status); }
            if (!destinations.Add((link.Kind,link.Kind == "github" ? link.Url.ToLowerInvariant() : link.Url)))
                throw new ProjectProblem("Projektet har allerede et link af samme type til den adresse.");
            result.Add(link);
        }
        return result.ToArray();
    }

    public Project SaveProject(ProjectChange change, Guid actor, IReadOnlyList<Target> targets)
    {
        if (change == null || change.Id == Guid.Empty || actor == Guid.Empty ||
            (change.Id == null && change.Version != 0) || change.TeamIds == null || change.DatabaseIds == null ||
            change.Access == null || change.Links == null)
            throw new ProjectProblem("Ugyldige projektoplysninger.");
        var name = change.Name?.Trim().Normalize(NormalizationForm.FormC);
        var description = change.Description?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80 || name.Any(char.IsControl))
            throw new ProjectProblem("Projektnavnet skal være mellem 1 og 80 tegn.");
        if (description.Length > 1000 || description.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            throw new ProjectProblem("Brug en beskrivelse på højst 1000 tegn.");

        using var db = Open();
        using var tx = db.BeginTransaction();
        var previous = change.Id.HasValue ? CurrentProject(db,tx,change.Id.Value,change.Version) : null;
        var teams = ProjectTeams(db,tx,change.TeamIds);
        CheckProjectAccess(change,previous,targets);
        var links = ProjectUrls(change.Links,previous);
        var project = new Project(change.Id ?? Guid.NewGuid(),name,change.Version+1,description,teams,
            change.DatabaseIds,change.Access,links);
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$id",project.Id.ToString());
        q.Parameters.AddWithValue("$name",name);
        q.Parameters.AddWithValue("$key",name.ToUpperInvariant());
        q.Parameters.AddWithValue("$version",project.Version);
        q.Parameters.AddWithValue("$description",description);
        q.Parameters.AddWithValue("$actor",actor.ToString());
        q.Parameters.AddWithValue("$snapshot",JsonSerializer.Serialize(project));
        q.CommandText = "SELECT EXISTS(SELECT 1 FROM projects WHERE name_key=$key AND id<>$id)";
        if ((long)q.ExecuteScalar()! != 0) throw new ProjectProblem("Der findes allerede et projekt med det navn.");
        q.CommandText = """
            INSERT INTO projects(id,name,name_key,version,description) VALUES($id,$name,$key,$version,$description)
                ON CONFLICT(id) DO UPDATE SET name=$name,name_key=$key,version=$version,description=$description;
            DELETE FROM project_teams WHERE project_id=$id;
            DELETE FROM project_databases WHERE project_id=$id
                AND db_id NOT IN (SELECT value FROM json_each($snapshot,'$.DatabaseIds'));
            DELETE FROM project_urls WHERE project_id=$id;
            INSERT INTO project_teams(project_id,team_id)
                SELECT $id,json_extract(value,'$.Id') FROM json_each($snapshot,'$.Teams');
            INSERT OR IGNORE INTO project_databases(project_id,db_id)
                SELECT $id,value FROM json_each($snapshot,'$.DatabaseIds');
            INSERT INTO project_access(project_id,team_id,db_id,access_level)
                SELECT $id,json_extract(value,'$.TeamId'),json_extract(value,'$.DatabaseId'),json_extract(value,'$.AccessLevel')
                FROM json_each($snapshot,'$.Access');
            INSERT INTO project_urls(id,project_id,version,kind,name,url,url_key)
                SELECT json_extract(value,'$.Id'),$id,json_extract(value,'$.Version'),json_extract(value,'$.Kind'),
                    json_extract(value,'$.Name'),json_extract(value,'$.Url'),
                    CASE WHEN json_extract(value,'$.Kind')='github' THEN lower(json_extract(value,'$.Url'))
                         ELSE json_extract(value,'$.Url') END
                FROM json_each($snapshot,'$.Links');
            INSERT INTO project_events(project_id,version,actor,snapshot) VALUES($id,$version,$actor,$snapshot);
            """;
        q.ExecuteNonQuery();
        tx.Commit();
        return project;
    }

    public void DeleteProject(Guid id, int version, Guid actor)
    {
        if (id == Guid.Empty || actor == Guid.Empty) throw new ProjectProblem("Ugyldigt projekt.");
        using var db = Open();
        using var tx = db.BeginTransaction();
        CurrentProject(db,tx,id,version);
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            DELETE FROM projects WHERE id=$id;
            INSERT INTO project_events(project_id,version,actor,snapshot) VALUES($id,$version,$actor,NULL);
            """;
        q.Parameters.AddWithValue("$id",id.ToString());
        q.Parameters.AddWithValue("$version",version+1);
        q.Parameters.AddWithValue("$actor",actor.ToString());
        q.ExecuteNonQuery();
        tx.Commit();
    }
}
