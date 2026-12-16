using System.Text.Json;
using Microsoft.Data.Sqlite;

record TeamListing(Guid Id, string Name, string Status, Guid? RequestId);
record PendingJoin(Guid Id, Guid TeamId, Guid UserId, string Message, string CreatedAt);
sealed class JoinProblem(string message, int status = 400) : Exception(message)
{
    public int Status => status;
}

sealed partial class Grants
{
    private const string JoinSchema = """
        CREATE TABLE IF NOT EXISTS team_join_requests(
            id TEXT PRIMARY KEY, team_id TEXT NOT NULL REFERENCES teams(id) ON DELETE CASCADE,
            user_id TEXT NOT NULL, message TEXT NOT NULL, created_at TEXT NOT NULL,
            declined INTEGER NOT NULL DEFAULT 0 CHECK(declined IN (0,1)),
            UNIQUE(team_id,user_id)
        );
        CREATE INDEX IF NOT EXISTS team_pending ON team_join_requests(created_at) WHERE declined=0;
        CREATE TRIGGER IF NOT EXISTS team_join_insert AFTER INSERT ON team_members BEGIN
            DELETE FROM team_join_requests WHERE team_id=NEW.team_id AND user_id=NEW.user_id;
        END;
        CREATE TRIGGER IF NOT EXISTS team_join_update AFTER UPDATE OF added_by ON team_members BEGIN
            DELETE FROM team_join_requests WHERE team_id=NEW.team_id AND user_id=NEW.user_id;
        END;
        """;

    public List<TeamListing> TeamDirectory(Guid user, bool admin)
    {
        if (user == Guid.Empty) return [];
        using var db = Open();
        return ReadDirectory(db,null,user,admin,null);
    }

    private static List<TeamListing> ReadDirectory(SqliteConnection db, SqliteTransaction? tx,
        Guid user, bool admin, Guid? teamId)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT t.id,t.name,
                CASE WHEN m.user_id IS NOT NULL THEN 'member' WHEN r.declined=0 THEN 'pending'
                     WHEN r.declined=1 THEN 'declined' ELSE 'none' END,
                CASE WHEN m.user_id IS NULL AND r.declined=0 THEN r.id END
            FROM teams t
            LEFT JOIN team_members m ON m.team_id=t.id AND m.user_id=$user AND ($admin OR m.added_by<>m.user_id)
            LEFT JOIN team_join_requests r ON r.team_id=t.id AND r.user_id=$user
            WHERE $team IS NULL OR t.id=$team ORDER BY t.name_key
            """;
        q.Parameters.AddWithValue("$user",user.ToString());
        q.Parameters.AddWithValue("$admin",admin);
        q.Parameters.AddWithValue("$team",(object?)teamId?.ToString() ?? DBNull.Value);
        using var r = q.ExecuteReader();
        var result = new List<TeamListing>();
        while (r.Read())
            result.Add(new(Guid.Parse(r.GetString(0)),r.GetString(1),r.GetString(2),
                r.IsDBNull(3) ? null : Guid.Parse(r.GetString(3))));
        return result;
    }

    public List<PendingJoin> PendingJoins()
    {
        using var db = Open();
        using var q = db.CreateCommand();
        q.CommandText = """
            SELECT id,team_id,user_id,message,created_at FROM team_join_requests
            WHERE declined=0 ORDER BY created_at,id
            """;
        using var r = q.ExecuteReader();
        var result = new List<PendingJoin>();
        while (r.Read())
            result.Add(new(Guid.Parse(r.GetString(0)),Guid.Parse(r.GetString(1)),Guid.Parse(r.GetString(2)),
                r.GetString(3),r.GetString(4)));
        return result;
    }

    public PendingJoin RequestTeam(Guid teamId, Guid user, string? message, bool admin = false)
    {
        if (teamId == Guid.Empty || user == Guid.Empty) throw new JoinProblem("Ugyldig anmodning.");
        message = message?.Trim() ?? "";
        if (message.Length > 300 || message.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            throw new JoinProblem("Brug en besked på højst 300 tegn.");

        using var db = Open();
        using var tx = db.BeginTransaction();
        var team = ReadDirectory(db,tx,user,admin,teamId).SingleOrDefault()
            ?? throw new JoinProblem("Teamet findes ikke længere.",404);
        if (team.Status == "member") throw new JoinProblem("Du er allerede medlem af teamet.",409);
        if (team.Status == "pending") throw new JoinProblem("Du har allerede en åben anmodning.",409);

        // A new attempt replaces a declined request with a fresh id. An old
        // approval or withdrawal can never act on the replacement.
        var request = new PendingJoin(Guid.NewGuid(),teamId,user,message,DateTimeOffset.UtcNow.ToString("O"));
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO team_join_requests(id,team_id,user_id,message,created_at)
                VALUES($id,$team,$user,$message,$at)
            ON CONFLICT(team_id,user_id) DO UPDATE SET
                id=$id,message=$message,created_at=$at,declined=0
            """;
        q.Parameters.AddWithValue("$id",request.Id.ToString());
        q.Parameters.AddWithValue("$team",teamId.ToString());
        q.Parameters.AddWithValue("$user",user.ToString());
        q.Parameters.AddWithValue("$message",message);
        q.Parameters.AddWithValue("$at",request.CreatedAt);
        q.ExecuteNonQuery();
        tx.Commit();
        return request;
    }

    public void WithdrawRequest(Guid requestId, Guid user)
    {
        if (requestId == Guid.Empty || user == Guid.Empty) throw new JoinProblem("Ugyldig anmodning.");
        using var db = Open();
        using var q = db.CreateCommand();
        q.CommandText = "DELETE FROM team_join_requests WHERE id=$id AND user_id=$user AND declined=0";
        q.Parameters.AddWithValue("$id",requestId.ToString());
        q.Parameters.AddWithValue("$user",user.ToString());
        if (q.ExecuteNonQuery() != 1) throw new JoinProblem("Anmodningen findes ikke længere.",404);
    }

    public void DecideRequest(Guid requestId, Guid actor, bool approve, IReadOnlySet<Guid> activeUsers, string scope)
    {
        if (requestId == Guid.Empty || actor == Guid.Empty) throw new JoinProblem("Ugyldig anmodning.");
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$id",requestId.ToString());
        if (approve)
        {
            q.CommandText = "SELECT team_id,user_id FROM team_join_requests WHERE id=$id AND declined=0";
            Guid teamId, user;
            using (var r = q.ExecuteReader())
            {
                if (!r.Read()) throw new JoinProblem("Anmodningen findes ikke længere.",404);
                teamId = Guid.Parse(r.GetString(0));
                user = Guid.Parse(r.GetString(1));
            }
            if (user == actor) throw new JoinProblem("Du kan ikke godkende din egen anmodning.",403);
            if (!activeUsers.Contains(user)) throw new JoinProblem("Brugeren er ikke aktiv i Mercantec Auth.");
            CheckTeamScope(db,tx,teamId,scope);
            AddTeamMember(db,tx,teamId,user,actor);
        }
        else
        {
            q.CommandText = "UPDATE team_join_requests SET declined=1,message='' WHERE id=$id AND declined=0";
            if (q.ExecuteNonQuery() != 1) throw new JoinProblem("Anmodningen findes ikke længere.",404);
        }
        tx.Commit();
    }

    // Both approval and an independent invitation resolve the request via the
    // membership triggers. Only another admin can replace a self-assignment.
    private static Team AddTeamMember(SqliteConnection db, SqliteTransaction tx, Guid teamId, Guid user, Guid actor)
    {
        if (teamId == Guid.Empty || user == Guid.Empty || actor == Guid.Empty)
            throw new TeamProblem("Ugyldigt team eller bruger.");
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$team",teamId.ToString());
        q.Parameters.AddWithValue("$user",user.ToString());
        q.Parameters.AddWithValue("$actor",actor.ToString());
        q.CommandText = "UPDATE teams SET version=version+1 WHERE id=$team";
        if (q.ExecuteNonQuery() != 1) throw new TeamProblem("Teamet findes ikke længere.",404);
        q.CommandText = """
            INSERT INTO team_members(team_id,user_id,added_by) VALUES($team,$user,$actor)
            ON CONFLICT(team_id,user_id) DO UPDATE SET added_by=$actor
                WHERE added_by=user_id AND user_id<>$actor
            """;
        if (q.ExecuteNonQuery() != 1) throw new TeamProblem("Brugeren er allerede medlem af teamet.",409);
        var team = ReadTeams(db,tx,teamId).Single();
        q.Parameters.AddWithValue("$version",team.Version);
        q.Parameters.AddWithValue("$snapshot",JsonSerializer.Serialize(team));
        q.CommandText = "INSERT INTO team_events(team_id,version,actor,snapshot) VALUES($team,$version,$actor,$snapshot)";
        q.ExecuteNonQuery();
        return team;
    }
}
