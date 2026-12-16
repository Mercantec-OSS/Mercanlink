using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

record TeamProject(Guid Id, string Name, TeamDatabase[] Databases, bool Indirect);
record TeamScope(Guid Id, string Name, string Revision, Guid[] MemberIds, TeamDatabase[] Databases, TeamProject[] Projects);

sealed partial class Grants
{
    // Team membership grants access outside the current project too. The version
    // of each linked project covers changes not reflected in the team's version.
    public Dictionary<Guid,TeamScope> TeamScopes()
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred:true);
        return ReadScopes(db,tx);
    }

    private static Dictionary<Guid,TeamScope> ReadScopes(SqliteConnection db, SqliteTransaction tx, Guid? id=null)
    {
        var teams = ReadTeams(db,tx,id);
        var projects = ReadProjects(db,tx,null,Guid.Empty,true,[]);
        var result = new Dictionary<Guid,TeamScope>();
        foreach (var t in teams)
        {
            var attached = projects.Where(p=>p.Teams.Any(team=>team.Id==t.Id)).Select(p=>p.Id).ToHashSet();
            // The project browser also shows links for every visible database.
            var visible = projects.SelectMany(p=>p.Access).Where(a=>a.TeamId==t.Id).Select(a=>a.DatabaseId)
                .Concat(t.Databases.Select(d=>d.DatabaseId)).ToHashSet();
            var linked = projects.Where(p=>attached.Contains(p.Id) || p.DatabaseIds.Any(visible.Contains))
                .OrderBy(p=>p.Id).ToArray();
            var stamp = JsonSerializer.SerializeToUtf8Bytes(new {
                t.Id,t.Version,Projects=linked.Select(p=>new { p.Id,p.Version })
            });
            var revision = Convert.ToHexStringLower(SHA256.HashData(stamp));
            result[t.Id] = new(t.Id,t.Name,revision,t.MemberIds,t.Databases,
                linked.Select(p=>new TeamProject(p.Id,p.Name,p.Access.Where(a=>a.TeamId==t.Id)
                    .Select(a=>new TeamDatabase(a.DatabaseId,a.AccessLevel)).ToArray(),!attached.Contains(p.Id))).ToArray());
        }
        return result;
    }

    private static void CheckTeamScope(SqliteConnection db, SqliteTransaction tx, Guid teamId, string? revision)
    {
        if (!ReadScopes(db,tx,teamId).TryGetValue(teamId,out var scope))
            throw new TeamProblem("Teamet findes ikke længere.",404);
        if (scope.Revision != revision)
            throw new TeamProblem("Teamet eller dets projekter er ændret. Hent det nyeste overblik før godkendelse.",409);
    }
}
