using System.Runtime.CompilerServices;

static class MembershipChecks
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
            catch (ProjectProblem ex) when (ex.Status == status) { passed++; return; }
            catch (TeamProblem ex) when (ex.Status == status) { passed++; return; }
            throw new InvalidOperationException($"Expected {status} for {assertion}");
        }
        var admin=Guid.NewGuid();
        var alice=Guid.NewGuid();
        var bob=Guid.NewGuid();
        var people=new HashSet<Guid> { admin,alice,bob };
        Target[] targets=[new("dev","DEV","test.invalid",5432,"appdb","dev"),
                          new("prod","PROD","test.invalid",5432,"appdb","prod")];
        var g=new Grants(file);
        var p=g.SaveProject(new(null,"App",0,null,[],["dev"],[],[]),admin,targets);
        ProjectPeople State()=>g.People(p.Id);
        void Change(PeopleChange change)=>g.ChangePeople(p.Id,change,admin,people,targets);
        var teamChange=new PeopleChange(1,"create-team",Name:"Hold A",MemberIds:[alice],Databases:[new("dev","read")]);
        Reject(400,()=>Change(teamChange with { Databases=[new("prod","read")] }));
        Reject(400,()=>Change(teamChange with { MemberIds=[admin] }));
        Reject(400,()=>Change(teamChange with { MemberIds=[Guid.NewGuid()] }));
        Check(g.Teams().Count==0 && State().Version==1);
        Change(teamChange);
        var linked=State().Teams.Single();
        Check(State().Version==2 && linked.MemberIds.SequenceEqual([alice]) && linked.Databases.Length==0);
        Check(g.Effective(alice)["dev"]=="read" && g.Effective(bob).Count==0);
        Reject(409,()=>Change(teamChange));
        var unrelated=g.SaveTeam(new(null,0,"Andet",[],[]),admin,people,targets);
        Reject(400,()=>Change(new(2,"invite-team",bob,unrelated.Id,g.TeamScopes()[unrelated.Id].Revision)));
        var shared=g.SaveProject(new(null,"Fælles",0,null,[],["dev"],[],[]),admin,targets);
        Reject(409,()=>Change(new(2,"invite-team",bob,linked.Id,linked.Revision)));
        var prior=State().Teams.Single();
        Check(prior.Projects.Any(x=>x.Id==shared.Id && x.Indirect));
        var other=g.SaveProject(new(null,"Site",0,null,[linked.Id],["prod"],[new(linked.Id,"prod","edit")],[]),admin,targets);
        Reject(409,()=>Change(new(2,"invite-team",bob,linked.Id,prior.Revision)));
        Check(g.Effective(bob).Count==0);
        var invite=new PeopleChange(2,"invite",bob,Databases:[]);
        Reject(400,()=>Change(invite with { UserId=admin }));
        Reject(400,()=>Change(invite with { UserId=Guid.NewGuid() }));
        Reject(400,()=>Change(invite with { Databases=[new("dev","edit"),new("dev","read")] }));
        Reject(400,()=>Change(invite with { Databases=[new("prod","edit")] }));
        Change(invite);
        Check(g.Projects(bob,false,[]).Single().Id==p.Id && g.Effective(bob).Count==0);
        Reject(409,()=>Change(invite with {Version=3}));
        Change(new(3,"update",bob,Databases:[new("dev","edit")]));
        Check(g.Effective(bob)["dev"]=="edit" && g.ProjectAssignments().Single().UserId==bob);
        Change(new(4,"update",bob,Databases:[new("dev","read")]));
        Check(g.Effective(bob)["dev"]=="read");
        var edit=new ProjectChange(p.Id,p.Name,5,"Tekst",[linked.Id],["dev"],[new(linked.Id,"dev","read")],[]);
        g.SaveProject(edit,admin,targets);
        Check(g.Effective(bob)["dev"]=="read");
        g.SaveProject(edit with {Version=6,DatabaseIds=[],Access=[]},admin,targets);
        Check(g.ProjectAssignments().Count==0 && State().People.Single().Databases.Length==0);
        g.SaveProject(edit with {Version=7},admin,targets);
        Check(g.Effective(bob).Count==0);
        g.RequestTeam(linked.Id,bob,null);
        Change(new(8,"invite-team",bob,linked.Id,State().Teams.Single().Revision));
        Check(g.PendingJoins().Count==0 && g.Effective(bob)["prod"]=="edit");
        Change(new(8,"update",bob,Databases:[new("dev","edit")]));
        Check(g.Effective(bob)["dev"]=="edit");
        people.Remove(bob);
        Change(new(9,"remove",bob));
        Check(State().People.Count==0 && g.Effective(bob)["dev"]=="read");
        g.DeleteProject(p.Id,10,admin);
        Check(!g.Effective(bob).ContainsKey("dev") && g.Effective(bob)["prod"]=="edit");
        g.DeleteProject(other.Id,other.Version,admin);
        Check(g.Effective(bob).Count==0);
        return passed;
    }
}
