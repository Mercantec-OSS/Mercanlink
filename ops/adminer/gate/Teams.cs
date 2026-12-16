using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

record TeamDatabase(string DatabaseId, string AccessLevel);
record Team(Guid Id, string Name, int Version, Guid[] MemberIds, TeamDatabase[] Databases);
record TeamChange(Guid? Id, [property:JsonRequired] int Version, string Name, Guid[] MemberIds, TeamDatabase[] Databases);
record TeamDeletion([property:JsonRequired] int Version);
record TeamSource(string Name, string AccessLevel, string? ProjectName = null);
sealed class TeamProblem(string message, int status = 400) : Exception(message)
{
    public int Status => status;
}

sealed partial class Grants
{
    private const string TeamSchema = """
        CREATE TABLE IF NOT EXISTS teams(
            id TEXT PRIMARY KEY, name TEXT NOT NULL, name_key TEXT NOT NULL UNIQUE,
            version INTEGER NOT NULL CHECK(version > 0)
        );
        CREATE TABLE IF NOT EXISTS team_members(
            team_id TEXT NOT NULL REFERENCES teams(id) ON DELETE CASCADE,
            user_id TEXT NOT NULL, added_by TEXT NOT NULL,
            PRIMARY KEY(team_id,user_id)
        );
        CREATE INDEX IF NOT EXISTS team_user ON team_members(user_id,team_id);
        CREATE TABLE IF NOT EXISTS team_databases(
            team_id TEXT NOT NULL REFERENCES teams(id) ON DELETE CASCADE,
            db_id TEXT NOT NULL, access_level TEXT NOT NULL CHECK(access_level IN ('read','edit')),
            PRIMARY KEY(team_id,db_id)
        );
        CREATE TABLE IF NOT EXISTS team_events(
            team_id TEXT NOT NULL, version INTEGER NOT NULL, actor TEXT NOT NULL,
            at_utc TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, snapshot TEXT,
            PRIMARY KEY(team_id,version)
        );
        """;

    // Both the catalogue and every database action use the same live snapshot.
    // Do not copy inherited access into the personal invitation history.
    public Dictionary<string,string> Effective(Guid user, bool admin = false,
        Dictionary<string,List<TeamSource>>? sources = null)
    {
        using var db = Open();
        using var q = db.CreateCommand();
        q.CommandText = """
            SELECT db_id,access_level,NULL,NULL FROM active
              WHERE user_id=$user AND ($admin OR actor<>user_id)
            UNION ALL
            SELECT d.db_id,d.access_level,t.name,NULL FROM team_members m
              JOIN teams t ON t.id=m.team_id JOIN team_databases d ON d.team_id=t.id
              WHERE m.user_id=$user AND ($admin OR m.added_by<>m.user_id)
            UNION ALL
            SELECT a.db_id,a.access_level,t.name,p.name FROM team_members m
              JOIN teams t ON t.id=m.team_id JOIN project_access a ON a.team_id=t.id
              JOIN projects p ON p.id=a.project_id
              WHERE m.user_id=$user AND ($admin OR m.added_by<>m.user_id)
            UNION ALL
            SELECT a.db_id,a.access_level,'Personlig adgang',p.name
              FROM project_member_access a JOIN projects p ON p.id=a.project_id
              WHERE a.user_id=$user
            ORDER BY 1,3,4
            """;
        q.Parameters.AddWithValue("$user", user.ToString());
        q.Parameters.AddWithValue("$admin", admin);
        using var reader = q.ExecuteReader();
        var result = new Dictionary<string,string>();
        while (reader.Read())
        {
            var id = reader.GetString(0);
            var level = reader.GetString(1);
            if (level == "edit" || !result.ContainsKey(id)) result[id] = level;
            if (sources == null || reader.IsDBNull(2)) continue;
            if (!sources.TryGetValue(id, out var list)) sources[id] = list = [];
            list.Add(new(reader.GetString(2), level, reader.IsDBNull(3) ? null : reader.GetString(3)));
        }
        return result;
    }

    public List<Team> Teams()
    {
        using var db = Open();
        return ReadTeams(db, null, null);
    }

    private static List<Team> ReadTeams(SqliteConnection db, SqliteTransaction? tx, Guid? id)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT t.id,t.name,t.version,
                (SELECT json_group_array(m.user_id) FROM team_members m WHERE m.team_id=t.id),
                (SELECT json_group_array(json_object('DatabaseId',d.db_id,'AccessLevel',d.access_level))
                 FROM team_databases d WHERE d.team_id=t.id)
            FROM teams t WHERE $id IS NULL OR t.id=$id ORDER BY t.name_key
            """;
        q.Parameters.AddWithValue("$id", (object?)id?.ToString() ?? DBNull.Value);
        using var r = q.ExecuteReader();
        var teams = new List<Team>();
        while (r.Read())
            teams.Add(new(Guid.Parse(r.GetString(0)), r.GetString(1), r.GetInt32(2),
                JsonSerializer.Deserialize<Guid[]>(r.GetString(3))!,
                JsonSerializer.Deserialize<TeamDatabase[]>(r.GetString(4))!));
        return teams;
    }

    private static Team Current(SqliteConnection db, SqliteTransaction tx, Guid id, int version)
    {
        var previous = ReadTeams(db,tx,id).SingleOrDefault()
            ?? throw new TeamProblem("Teamet findes ikke længere.",404);
        if (previous.Version != version)
            throw new TeamProblem("Teamet er ændret af en anden. Hent det igen, før du gemmer.",409);
        return previous;
    }

    public Team SaveTeam(TeamChange change, Guid actor, IReadOnlySet<Guid> activeUsers,
        IReadOnlyList<Target> targets)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        var saved = WriteTeam(db,tx,change,actor,activeUsers,targets);
        tx.Commit();
        return saved;
    }

    private static Team WriteTeam(SqliteConnection db, SqliteTransaction tx, TeamChange change, Guid actor,
        IReadOnlySet<Guid> activeUsers, IReadOnlyList<Target> targets)
    {
        var name = change.Name?.Trim().Normalize(NormalizationForm.FormC);
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80 || name.Any(char.IsControl))
            throw new TeamProblem("Teamnavnet skal være mellem 1 og 80 tegn.");
        if (change.Id == Guid.Empty || actor == Guid.Empty || (change.Id == null && change.Version != 0)
            || change.MemberIds == null || change.Databases == null)
            throw new TeamProblem("Ugyldige teamoplysninger.");

        var previous = change.Id.HasValue ? Current(db,tx,change.Id.Value,change.Version) : null;
        var members = new HashSet<Guid>();
        var existing = previous?.MemberIds.ToHashSet() ?? [];
        foreach (var member in change.MemberIds)
            if (member == Guid.Empty || !members.Add(member) ||
                (!existing.Contains(member) && !activeUsers.Contains(member)))
                throw new TeamProblem("Vælg hver bruger én gang. Nye medlemmer skal være aktive i Mercantec Auth.");

        var catalogue = targets.ToDictionary(t => t.Id);
        var databases = new HashSet<string>();
        foreach (var item in change.Databases)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.DatabaseId) || !databases.Add(item.DatabaseId)
                || item.AccessLevel is not ("read" or "edit"))
                throw new TeamProblem("Vælg ét gyldigt adgangsniveau pr. database.");
            // A temporary Lab outage must not silently erase assignments.
            if (!catalogue.TryGetValue(item.DatabaseId, out var target))
            {
                if (previous?.Databases.Contains(item) != true)
                    throw new TeamProblem("Databasen er utilgængelig. Bevar niveauet eller fjern adgangen.");
            }
            else if (item.AccessLevel == "edit" && !target.SupportsEdit)
                throw new TeamProblem("Databasen tillader kun læsning.");
        }

        var team = new Team(change.Id ?? Guid.NewGuid(),name,change.Version + 1,change.MemberIds,change.Databases);
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$id", team.Id.ToString());
        q.Parameters.AddWithValue("$name", name);
        q.Parameters.AddWithValue("$key", name.ToUpperInvariant());
        q.Parameters.AddWithValue("$version", team.Version);
        q.Parameters.AddWithValue("$actor", actor.ToString());
        q.Parameters.AddWithValue("$snapshot", JsonSerializer.Serialize(team));
        q.CommandText = "SELECT EXISTS(SELECT 1 FROM teams WHERE name_key=$key AND id<>$id)";
        if ((long)q.ExecuteScalar()! != 0) throw new TeamProblem("Der findes allerede et team med det navn.");
        // Keep added_by on unchanged memberships, especially on self-enrolment.
        q.CommandText = """
            INSERT INTO teams(id,name,name_key,version) VALUES($id,$name,$key,$version)
                ON CONFLICT(id) DO UPDATE SET name=$name,name_key=$key,version=$version;
            DELETE FROM team_members WHERE team_id=$id
                AND user_id NOT IN (SELECT value FROM json_each($snapshot,'$.MemberIds'));
            INSERT INTO team_members(team_id,user_id,added_by)
                SELECT $id,value,$actor FROM json_each($snapshot,'$.MemberIds') WHERE true
                ON CONFLICT(team_id,user_id) DO NOTHING;
            DELETE FROM team_databases WHERE team_id=$id;
            INSERT INTO team_databases(team_id,db_id,access_level)
                SELECT $id,json_extract(value,'$.DatabaseId'),json_extract(value,'$.AccessLevel')
                FROM json_each($snapshot,'$.Databases');
            INSERT INTO team_events(team_id,version,actor,snapshot) VALUES($id,$version,$actor,$snapshot);
            """;
        q.ExecuteNonQuery();
        return team;
    }

    public void DeleteTeam(Guid id, int version, Guid actor)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        Current(db,tx,id,version);
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            UPDATE projects SET version=version+1
                WHERE id IN (SELECT project_id FROM project_teams WHERE team_id=$id);
            DELETE FROM teams WHERE id=$id;
            INSERT INTO team_events(team_id,version,actor,snapshot) VALUES($id,$version,$actor,NULL);
            """;
        q.Parameters.AddWithValue("$id", id.ToString());
        q.Parameters.AddWithValue("$version", version + 1);
        q.Parameters.AddWithValue("$actor", actor.ToString());
        q.ExecuteNonQuery();
        tx.Commit();
    }
}
