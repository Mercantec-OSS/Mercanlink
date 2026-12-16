using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.Json.Serialization;

record PeopleChange([property:JsonRequired] int Version, string Action, Guid? UserId=null, Guid? TeamId=null,
    string? Revision=null, string? Name=null, Guid[]? MemberIds=null, TeamDatabase[]? Databases=null);
record ProjectMember(Guid Id, TeamDatabase[] Databases);
record ProjectPeople(int Version, List<ProjectMember> People, TeamScope[] Teams);
record PersonalProjectAccess(Guid ProjectId,string Name,Guid UserId,string DatabaseId,string AccessLevel);

sealed partial class Grants
{
    private const string MembershipSchema = """
        CREATE TABLE IF NOT EXISTS project_members(
            project_id TEXT NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
            user_id TEXT NOT NULL, added_by TEXT NOT NULL CHECK(added_by<>user_id),
            PRIMARY KEY(project_id,user_id)
        );
        CREATE INDEX IF NOT EXISTS project_member_user ON project_members(user_id,project_id);
        CREATE TABLE IF NOT EXISTS project_member_access(
            project_id TEXT NOT NULL, user_id TEXT NOT NULL, db_id TEXT NOT NULL,
            access_level TEXT NOT NULL CHECK(access_level IN ('read','edit')),
            PRIMARY KEY(project_id,user_id,db_id),
            FOREIGN KEY(project_id,user_id) REFERENCES project_members(project_id,user_id) ON DELETE CASCADE,
            FOREIGN KEY(project_id,db_id) REFERENCES project_databases(project_id,db_id) ON DELETE CASCADE
        );
        CREATE INDEX IF NOT EXISTS project_member_db ON project_member_access(user_id,db_id);
        CREATE TABLE IF NOT EXISTS project_membership_events(
            project_id TEXT NOT NULL, version INTEGER NOT NULL, actor TEXT NOT NULL, action TEXT NOT NULL,
            user_id TEXT, team_id TEXT, levels TEXT, at_utc TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
            PRIMARY KEY(project_id,version)
        );
        """;

    public List<PersonalProjectAccess> ProjectAssignments()
    {
        using var db = Open();
        using var q = db.CreateCommand();
        q.CommandText = """
            SELECT p.id,p.name,a.user_id,a.db_id,a.access_level
            FROM project_member_access a JOIN projects p ON p.id=a.project_id
            ORDER BY p.name_key
            """;
        using var r = q.ExecuteReader();
        var rows = new List<PersonalProjectAccess>();
        while (r.Read()) rows.Add(new(Guid.Parse(r.GetString(0)),r.GetString(1),Guid.Parse(r.GetString(2)),
            r.GetString(3),r.GetString(4)));
        return rows;
    }

    private static List<ProjectMember> ReadPeople(SqliteConnection db, SqliteTransaction tx, Guid project)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT m.user_id,
               (SELECT json_group_array(json_object('DatabaseId',a.db_id,'AccessLevel',a.access_level))
                FROM project_member_access a WHERE a.project_id=m.project_id AND a.user_id=m.user_id)
            FROM project_members m WHERE m.project_id=$id ORDER BY m.user_id
            """;
        q.Parameters.AddWithValue("$id",project.ToString());
        using var r = q.ExecuteReader();
        var rows = new List<ProjectMember>();
        while (r.Read()) rows.Add(new(Guid.Parse(r.GetString(0)),JsonSerializer.Deserialize<TeamDatabase[]>(r.GetString(1))!));
        return rows;
    }

    public ProjectPeople People(Guid id)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred:true);
        var project = ReadProjects(db,tx,id,Guid.Empty,true,[]).SingleOrDefault()
            ?? throw new ProjectProblem("Projektet findes ikke længere.",404);
        var scopes = ReadScopes(db,tx);
        return new(project.Version,ReadPeople(db,tx,id),project.Teams.Select(t=>scopes[t.Id]).ToArray());
    }

    private static void CheckLevels(TeamDatabase[]? levels, Project project, IReadOnlyList<Target> targets, ProjectMember? before)
    {
        if (levels == null) throw new ProjectProblem("Vælg adgang til projektets databaser.");
        var catalog = targets.ToDictionary(d=>d.Id);
        var allowed = project.DatabaseIds.ToHashSet();
        foreach (var level in levels)
        {
            if (level == null || !allowed.Remove(level.DatabaseId) || level.AccessLevel is not ("read" or "edit"))
                throw new ProjectProblem("Vælg ét gyldigt niveau pr. database i projektet.");
            if (!catalog.TryGetValue(level.DatabaseId,out var target))
            {
                var old = before?.Databases.FirstOrDefault(d=>d.DatabaseId==level.DatabaseId);
                if (old == null || level.AccessLevel=="edit" && old.AccessLevel!="edit")
                    throw new ProjectProblem("Adgangen kan ikke udvides, mens databasen er utilgængelig.");
            }
            else if (level.AccessLevel=="edit" && !target.SupportsEdit)
                throw new ProjectProblem("Databasen tillader kun læsning.");
        }
    }

    // One transaction keeps team creation, project attachment and the reviewed
    // grant list together. Direct invitations never modify global grants.
    public void ChangePeople(Guid id, PeopleChange change, Guid actor, IReadOnlySet<Guid> activeUsers,
        IReadOnlyList<Target> targets)
    {
        if (id==Guid.Empty || actor==Guid.Empty || change.Version<1)
            throw new ProjectProblem("Ugyldigt projekt eller version.");
        using var db = Open();
        using var tx = db.BeginTransaction();
        var project = CurrentProject(db,tx,id,change.Version);
        var user = change.UserId;
        Guid? teamId = null;
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$id",id.ToString());
        q.Parameters.AddWithValue("$actor",actor.ToString());
        q.Parameters.AddWithValue("$user",(object?)user?.ToString() ?? DBNull.Value);
        if (change.Action == "create-team")
        {
            if (change.MemberIds == null || change.MemberIds.Contains(actor) || user.HasValue || change.TeamId.HasValue)
                throw new ProjectProblem("Vælg teamets medlemmer fra Mercantec Auth.");
            CheckLevels(change.Databases,project,targets,null);
            var team = WriteTeam(db,tx,new(null,0,change.Name??"",change.MemberIds,[]),actor,activeUsers,targets);
            teamId = team.Id;
            q.CommandText = """
                INSERT INTO project_teams(project_id,team_id) VALUES($id,$team);
                INSERT INTO project_access(project_id,team_id,db_id,access_level)
                    SELECT $id,$team,json_extract(value,'$.DatabaseId'),json_extract(value,'$.AccessLevel')
                    FROM json_each($levels);
                """;
        }
        else
        {
            if (!user.HasValue || user==Guid.Empty || change.MemberIds != null ||
                (change.Action!="remove" && (user==actor || !activeUsers.Contains(user.Value))))
                throw new ProjectProblem("Vælg en anden aktiv bruger fra Mercantec Auth.");
            if (change.Action=="invite-team")
            {
                if (change.TeamId is not Guid team || !project.Teams.Any(t=>t.Id==team) ||
                    change.Databases is {Length:>0})
                    throw new ProjectProblem("Vælg et tilknyttet team.");
                CheckTeamScope(db,tx,team,change.Revision);
                AddTeamMember(db,tx,team,user.Value,actor);
                // Membership changes the team version, not its project permissions.
                tx.Commit();
                return;
            }
            if (change.Action is not ("invite" or "update" or "remove") || change.TeamId.HasValue)
                throw new ProjectProblem("Ukendt handling.");
            var existing = ReadPeople(db,tx,id).SingleOrDefault(p=>p.Id==user.Value);
            if (existing == null && change.Action!="invite")
                throw new ProjectProblem("Brugeren er ikke længere inviteret til projektet.",404);
            if (existing != null && change.Action=="invite")
                throw new ProjectProblem("Brugeren er allerede inviteret til projektet.",409);
            if (change.Action=="remove")
                q.CommandText = "DELETE FROM project_members WHERE project_id=$id AND user_id=$user;";
            else
            {
                CheckLevels(change.Databases,project,targets,existing);
                q.CommandText = """
                    INSERT INTO project_members(project_id,user_id,added_by) VALUES($id,$user,$actor)
                        ON CONFLICT(project_id,user_id) DO NOTHING;
                    DELETE FROM project_member_access WHERE project_id=$id AND user_id=$user;
                    INSERT INTO project_member_access(project_id,user_id,db_id,access_level)
                        SELECT $id,$user,json_extract(value,'$.DatabaseId'),json_extract(value,'$.AccessLevel')
                        FROM json_each($levels);
                    """;
            }
        }
        q.Parameters.AddWithValue("$team",(object?)teamId?.ToString() ?? DBNull.Value);
        q.Parameters.AddWithValue("$levels",JsonSerializer.Serialize(change.Action=="remove" ? [] : change.Databases));
        q.Parameters.AddWithValue("$action",change.Action);
        q.Parameters.AddWithValue("$version",project.Version+1);
        q.CommandText += """

            UPDATE projects SET version=$version WHERE id=$id;
            INSERT INTO project_membership_events(project_id,version,actor,action,user_id,team_id,levels)
                VALUES($id,$version,$actor,$action,$user,$team,$levels);
            """;
        q.ExecuteNonQuery();
        tx.Commit();
    }
}
