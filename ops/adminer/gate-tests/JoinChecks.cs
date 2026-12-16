using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;

static class JoinChecks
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
            catch (JoinProblem ex) when (ex.Status == status) { passed++; return; }
            catch (TeamProblem ex) when (ex.Status == status) { passed++; return; }
            throw new InvalidOperationException($"Expected {status} for {assertion}");
        }

        var admin = Guid.NewGuid();
        var otherAdmin = Guid.NewGuid();
        var alice = Guid.NewGuid();
        var bob = Guid.NewGuid();
        var users = new HashSet<Guid> { admin, otherAdmin, alice, bob };
        Target[] targets = [
            new("dev","DEV","test.invalid",5432,"appdb","dev"),
            new("prod","PROD","test.invalid",5432,"appdb","prod")
        ];
        var grants = new Grants(file);
        Team Save(TeamChange change) => grants.SaveTeam(change,admin,users,targets);
        var b = Save(new(null,0,"Hold B",[],[]));
        var a = Save(new(null,0,"Hold A",[admin,bob],[new("dev","read")]));
        string Scope() => grants.TeamScopes()[a.Id].Revision;
        Team Current() => grants.Teams().Single(t => t.Id == a.Id);
        TeamListing Entry(Guid user, bool isAdmin = false) =>
            grants.TeamDirectory(user,isAdmin).Single(t => t.Id == a.Id);

        Check(grants.TeamDirectory(Guid.Empty,false).Count == 0);
        Check(grants.TeamDirectory(alice,false).SequenceEqual([
            new TeamListing(a.Id,a.Name,"none",null),new TeamListing(b.Id,b.Name,"none",null)]));
        Check(Entry(bob).Status == "member" && Entry(admin).Status == "none" && Entry(admin,true).Status == "member");
        Reject(409, () => grants.RequestTeam(a.Id,bob,null));
        Reject(409, () => grants.RequestTeam(a.Id,admin,null,true));
        Reject(400, () => grants.RequestTeam(Guid.Empty,alice,null));
        Reject(400, () => grants.RequestTeam(a.Id,Guid.Empty,null));
        Reject(404, () => grants.RequestTeam(Guid.NewGuid(),alice,null));
        Reject(400, () => grants.RequestTeam(a.Id,alice,new string('x',301)));
        Reject(400, () => grants.RequestTeam(a.Id,alice,"test\0test"));
        var first = grants.RequestTeam(a.Id,alice,"  Jeg går på\nHold A.  ");
        Reject(409, () => grants.RequestTeam(a.Id,alice,"ny besked"));
        grants = new Grants(file);
        Check(first.Id != Guid.Empty && first.UserId == alice && first.TeamId == a.Id);
        Check(first.Message == "Jeg går på\nHold A." && DateTimeOffset.TryParse(first.CreatedAt,out _));
        Check(grants.PendingJoins().Single() == first);
        Check(Entry(alice) == new TeamListing(a.Id,a.Name,"pending",first.Id));
        Check(Entry(otherAdmin) == new TeamListing(a.Id,a.Name,"none",null));
        Check(JsonSerializer.SerializeToElement(Entry(alice)).EnumerateObject().Select(p => p.Name)
            .ToHashSet().SetEquals(["Id","Name","Status","RequestId"]));
        Check(grants.Effective(alice).Count == 0 && Current().Version == 1);
        Reject(404, () => grants.WithdrawRequest(first.Id,bob));
        grants.WithdrawRequest(first.Id,alice);
        Check(Entry(alice).Status == "none" && grants.PendingJoins().Count == 0);
        Reject(404, () => grants.WithdrawRequest(first.Id,alice));

        var second = grants.RequestTeam(a.Id,alice,null);
        Check(second.Id != first.Id && second.Message == "");
        Reject(404, () => grants.DecideRequest(first.Id,admin,true,users,Scope()));
        users.Remove(alice);
        Reject(400, () => grants.DecideRequest(second.Id,admin,true,users,Scope()));
        Check(grants.PendingJoins().Single() == second);
        grants.DecideRequest(second.Id,admin,false,users,"");
        Check(grants.PendingJoins().Count == 0 && Entry(alice) == new TeamListing(a.Id,a.Name,"declined",null));
        Check(Current().Version == 1 && grants.Effective(alice).Count == 0);
        users.Add(alice);
        Reject(404, () => grants.WithdrawRequest(second.Id,alice));
        Reject(404, () => grants.DecideRequest(second.Id,admin,true,users,Scope()));
        var third = grants.RequestTeam(a.Id,alice,new string('x',300));
        Check(third.Id != second.Id && Entry(alice).RequestId == third.Id);
        Reject(404, () => grants.DecideRequest(second.Id,admin,false,users,""));
        Reject(404, () => grants.WithdrawRequest(second.Id,alice));
        Reject(403, () => grants.DecideRequest(third.Id,alice,true,users,Scope()));

        // Linking a project changes the reach of a membership without altering the team version.
        var priorScope = Scope();
        var project = grants.SaveProject(new(null,"Projekt",0,null,[a.Id],["prod"],[new(a.Id,"prod","edit")],[]),admin,targets);
        Reject(409, () => grants.DecideRequest(third.Id,otherAdmin,true,users,priorScope));
        Check(Current().Version == 1 && grants.PendingJoins().Single() == third && grants.Effective(alice).Count == 0);
        var revision = Scope();
        grants.DecideRequest(third.Id,otherAdmin,true,users,revision);
        grants = new Grants(file);
        var team = Current();
        Check(team.Version == 2 && team.MemberIds.ToHashSet().SetEquals([admin,bob,alice]));
        Check(team.Databases.SequenceEqual(a.Databases) && Entry(alice).Status == "member");
        Check(grants.Effective(alice)["dev"] == "read" && grants.Effective(alice)["prod"] == "edit");
        Check(grants.Effective(admin).Count == 0 && grants.Effective(bob)["prod"] == "edit");
        Check(grants.PendingJoins().Count == 0);
        Reject(404, () => grants.DecideRequest(third.Id,admin,true,users,Scope()));
        Reject(409, () => Save(new(a.Id,1,a.Name,a.MemberIds,a.Databases)));

        // A former admin can be approved independently, preserving the other memberships.
        var former = grants.RequestTeam(a.Id,admin,null);
        Reject(403, () => grants.DecideRequest(former.Id,admin,true,users,Scope()));
        Reject(409, () => grants.DecideRequest(former.Id,otherAdmin,true,users,revision));
        Check(Entry(admin).RequestId == former.Id && Entry(admin,true).RequestId == null);
        grants.DecideRequest(former.Id,otherAdmin,true,users,Scope());
        Check(grants.PendingJoins().Count == 0 && Entry(admin).Status == "member");
        Check(Current().Version == 3 && Current().MemberIds.ToHashSet().SetEquals(team.MemberIds));
        Check(grants.Effective(admin)["prod"] == "edit");
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=file }.ToString()))
        {
            db.Open();
            using var q = db.CreateCommand();
            q.Parameters.AddWithValue("$team",a.Id.ToString());
            q.CommandText = "SELECT version,actor,snapshot FROM team_events WHERE team_id=$team ORDER BY version";
            using var events = q.ExecuteReader();
            Check(events.Read() && events.GetInt32(0) == 1);
            foreach (var version in new[] { 2,3 })
            {
                Check(events.Read() && events.GetInt32(0) == version && events.GetString(1) == otherAdmin.ToString());
                var snapshot = JsonSerializer.Deserialize<Team>(events.GetString(2))!;
                Check(snapshot.Version == version && snapshot.MemberIds.ToHashSet().SetEquals(team.MemberIds));
            }
            Check(!events.Read());
        }

        // A separate invitation from the project must invalidate the outstanding
        // approval. A second invitation cannot overwrite the original approver.
        var invitee = Guid.NewGuid();
        users.Add(invitee);
        var outstanding = grants.RequestTeam(a.Id,invitee,null);
        void Invite(Guid actor) => grants.ChangePeople(project.Id,
            new(project.Version,"invite-team",invitee,a.Id,Scope()),actor,users,targets);
        Invite(admin);
        Check(Current().Version == 4 && grants.PendingJoins().Count == 0 && Entry(invitee).Status == "member");
        Reject(404, () => grants.DecideRequest(outstanding.Id,otherAdmin,true,users,Scope()));
        Reject(409, () => Invite(otherAdmin));
        Check(Current().Version == 4 && grants.Effective(invitee)["prod"] == "edit");
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=file }.ToString()))
        {
            db.Open();
            using var q = db.CreateCommand();
            q.Parameters.AddWithValue("$team",a.Id.ToString());
            q.CommandText = "SELECT user_id,added_by FROM team_members WHERE team_id=$team";
            using var members = q.ExecuteReader();
            var actors = new Dictionary<Guid,Guid>();
            while (members.Read()) actors.Add(Guid.Parse(members.GetString(0)),Guid.Parse(members.GetString(1)));
            Check(actors[invitee] == admin && actors[bob] == admin && actors[alice] == otherAdmin && actors[admin] == otherAdmin);
        }

        // The normal team editor closes only the corresponding requests. Removing
        // the member must not bring a declined or pending request back to life.
        var invited = grants.RequestTeam(b.Id,alice,null);
        var declined = grants.RequestTeam(b.Id,bob,null);
        grants.DecideRequest(declined.Id,admin,false,users,"");
        var pending = grants.RequestTeam(b.Id,otherAdmin,null);
        b = Save(new(b.Id,b.Version,b.Name,[alice,bob],[]));
        Check(grants.PendingJoins().Single() == pending);
        Reject(404, () => grants.DecideRequest(invited.Id,admin,true,users,""));
        b = Save(new(b.Id,b.Version,b.Name,[],[]));
        foreach (var user in new[] { alice,bob })
            Check(grants.TeamDirectory(user,false).Single(t => t.Id == b.Id).Status == "none");
        grants.DeleteTeam(b.Id,b.Version,admin);
        Check(grants.TeamDirectory(otherAdmin,false).Count == 1 && grants.PendingJoins().Count == 0);
        Reject(404, () => grants.DecideRequest(pending.Id,admin,true,users,""));
        return passed;
    }
}
