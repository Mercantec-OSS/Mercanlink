using System.Text.Json;
using System.Text.RegularExpressions;

static class MembershipApi
{
    private sealed record RequestNote(string? Message);
    private sealed record Decision(string? Revision);
    private static readonly Regex ActionPath = new(
        @"\A/api/(team-directory|join-requests|projects)/([0-9a-fA-F-]{36})/(request|approve|decline|withdraw|people)\z");

    public static bool Matches(string path) => path is "/api/team-directory" or "/api/join-requests"
        || ActionPath.IsMatch(path);

    public static async Task Handle(HttpContext ctx, string path, bool admin, Ticket ticket, Grants grants,
        DirectoryClient directory, Catalog catalog, PersonalLogins personal)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        var ct = ctx.RequestAborted;
        var actor = ticket.Sub;
        async Task Error(int code, string error)
        {
            res.StatusCode = code;
            await res.WriteAsJsonAsync(new {error},ct);
        }
        async Task<T> Read<T>() where T:class => await req.ReadFromJsonAsync<T>(ct) ?? throw new JsonException();
        async Task<HashSet<Guid>> Active() => (await directory.Users(ticket,ct)).Select(u=>u.Id).ToHashSet();
        async Task<Dictionary<Guid,DirectoryUser>> Users(bool needed) => needed
            ? (await directory.Users(ticket,ct)).ToDictionary(u=>u.Id) : [];
        DirectoryUser User(Dictionary<Guid,DirectoryUser> users, Guid id) =>
            users.GetValueOrDefault(id) ?? new(id,"Inaktiv bruger",null,true);
        if (req.Method=="POST" && !req.HasJsonContentType()) { await Error(400,"Forventede JSON."); return; }
        if (req.ContentLength > 1024*1024) { await Error(413,"Beskeden er for stor."); return; }
        var match = ActionPath.Match(path);
        var id = Guid.Empty;
        if (match.Success && !Guid.TryParseExact(match.Groups[2].Value,"D",out id))
        { await Error(400,"Ugyldigt id."); return; }
        var action = match.Groups[1].Value + "/" + match.Groups[3].Value;
        try
        {
            if (path=="/api/team-directory" && req.Method=="GET")
            {
                await res.WriteAsJsonAsync(grants.TeamDirectory(actor,admin),ct);
                return;
            }
            if (action=="team-directory/request" && req.Method=="POST")
            {
                var note = await Read<RequestNote>();
                grants.RequestTeam(id,actor,note.Message,admin);
            }
            else if (action=="join-requests/withdraw" && req.Method=="POST")
                grants.WithdrawRequest(id,actor);
            else if (!admin) { await Error(403,"Ingen adgang."); return; }
            else if (path=="/api/join-requests" && req.Method=="GET")
            {
                var pending = grants.PendingJoins();
                var scopes = grants.TeamScopes();
                var users = await Users(pending.Count>0);
                var result = pending.Where(r=>scopes.ContainsKey(r.TeamId)).Select(r=>{
                    var t = scopes[r.TeamId];
                    return new { r.Id, user=User(users,r.UserId), r.Message, r.CreatedAt,
                        team=new { t.Id,t.Name,t.Revision,t.Databases,t.Projects } };
                });
                await res.WriteAsJsonAsync(result,ct);
                return;
            }
            else if (req.Method=="POST" && action is "join-requests/approve" or "join-requests/decline")
            {
                var decision = await Read<Decision>();
                var approve = action=="join-requests/approve";
                HashSet<Guid> active = approve ? await Active() : [];
                await personal.Mutate(()=>grants.DecideRequest(id,actor,approve,active,decision.Revision??""),ct);
            }
            else if (action=="projects/people" && req.Method=="GET")
            {
                var state = grants.People(id);
                var users = await Users(state.People.Count>0);
                var people = state.People.Select(p=>{
                    var u = User(users,p.Id);
                    return new { u.Id,u.DisplayName,u.Email,u.IsDisabled,p.Databases };
                });
                await res.WriteAsJsonAsync(new {state.Version,people,state.Teams},ct);
                return;
            }
            else if (action=="projects/people" && req.Method=="POST")
            {
                var change = await Read<PeopleChange>();
                HashSet<Guid> active = change.Action=="remove" ? [] : await Active();
                List<Target> targets = change.Action is "remove" or "invite-team" ? [] : await catalog.Get(ct);
                await personal.Mutate(()=>grants.ChangePeople(id,change,actor,active,targets),ct);
            }
            else { await Error(404,"Handlingen findes ikke."); return; }
            res.StatusCode=204;
        }
        catch (JoinProblem e) { await Error(e.Status,e.Message); }
        catch (TeamProblem e) { await Error(e.Status,e.Message); }
        catch (ProjectProblem e) { await Error(e.Status,e.Message); }
        catch (JsonException) { await Error(400,"Ugyldige oplysninger om medlemskab."); }
    }
}
