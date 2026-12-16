using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

static class PersonalChecks
{
    sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1800000000);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    sealed class Issuer : IPersonalIssuer
    {
        public readonly ConcurrentDictionary<string,DateTimeOffset> Active = new();
        public readonly ConcurrentBag<string> Disabled = new();
        public string Verifier = "";
        public bool Offline, Reject;
        public TaskCompletionSource? Hold;
        public async Task Issue(PersonalLease lease, string verifier, DateTimeOffset until, CancellationToken ct)
        {
            if (Hold != null) await Hold.Task.WaitAsync(ct);
            Verifier = verifier;
            await Renew(lease,until,ct);
        }
        public Task Renew(PersonalLease lease, DateTimeOffset until, CancellationToken ct)
        {
            if (Offline) throw new IOException("fixture-offline");
            if (Reject) throw new PostgresException("fixture-rejected","ERROR","ERROR","28000");
            Active[lease.Login] = until;
            return Task.CompletedTask;
        }
        public Task Disable(PersonalLease lease, CancellationToken ct)
        {
            if (Offline) throw new IOException("fixture-offline");
            Active.TryRemove(lease.Login,out _);
            Disabled.Add(lease.Login);
            return Task.CompletedTask;
        }
    }

    public static async Task<int> Run(string file)
    {
        int passed = 0;
        void Check(bool ok, [CallerArgumentExpression(nameof(ok))] string? assertion = null)
        {
            if (!ok) throw new InvalidOperationException($"Failed: {assertion}");
            passed++;
        }
        var ct = CancellationToken.None;
        var admin = Guid.NewGuid();
        var student = Guid.NewGuid();
        var other = Guid.NewGuid();
        var clock = new Clock();
        var issuer = new Issuer();
        var key = RandomNumberGenerator.GetBytes(32);
        var grants = new Grants(file);
        var prod = new Target("prod","PROD","test.invalid",20544,"appdb","prod");
        var dev = new Target("dev","DEV","test.invalid",20543,"appdb","dev");
        var lab = new Target("lab-2","Lab","test.invalid",20434,"lab_two","lab");
        List<Target> targets = [prod,dev,lab];
        PersonalLogins Service(Grants state) => new(state, _ => Task.FromResult(targets),
            NullLogger.Instance, issuer, clock, () => key.ToArray());
        using var service = Service(grants);
        async Task<JsonElement> Request(Guid user, Target target, bool isAdmin = false, int status = 200,
            PersonalLogins? gateway = null)
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Method = "POST";
            ctx.Request.ContentType = "application/json";
            using var body = new MemoryStream();
            ctx.Response.Body = body;
            await (gateway ?? service).Handle(ctx,target,user,isAdmin);
            Check(ctx.Response.StatusCode == status);
            Check(ctx.Response.Headers.CacheControl.ToString().Contains("no-store"));
            var result = JsonSerializer.Deserialize<JsonElement>(body.ToArray());
            Check(result.TryGetProperty("password",out _) == (status == 200));
            if (status != 200) Check(!result.GetRawText().Contains("fixture-"));
            return result;
        }
        Task Grant(Guid user, Target db, string? level) =>
            service.Mutate(() => grants.Update(new(db.Id,user,level != null,level),admin),ct);
        static string User(JsonElement e) => e.GetProperty("username").GetString()!;
        static string Password(JsonElement e) => e.GetProperty("password").GetString()!;

        await Request(student,prod,status:403);
        await Grant(student,prod,"read");
        await Request(student,prod with {Database="changed"},status:403);
        var first = await Request(student,prod with {CanEdit=true});
        var expires = first.GetProperty("expiresAt").GetDateTimeOffset();
        Check(!first.GetProperty("canEdit").GetBoolean());
        Check(Regex.IsMatch(User(first),@"^ds_[a-f0-9]{32}$"));
        Check(Regex.IsMatch(Password(first),@"^[A-Za-z0-9_-]{43}$"));
        Check(expires == clock.Now.AddHours(24));
        Check(issuer.Active[User(first)] == clock.Now.AddMinutes(5));
        var fields = issuer.Verifier.Split('$',':');
        Check(fields.Length == 5 && fields[0] == "SCRAM-SHA-256" && fields[1] == "4096");
        var salt = Convert.FromBase64String(fields[2]);
        Check(salt.Length == 16);
        var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(Password(first)),salt,4096,HashAlgorithmName.SHA256,32);
        Check(fields[3] == Convert.ToBase64String(SHA256.HashData(HMACSHA256.HashData(salted,"Client Key"u8))));
        Check(fields[4] == Convert.ToBase64String(HMACSHA256.HashData(salted,"Server Key"u8)));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var onDisk = Encoding.ASCII.GetString(File.ReadAllBytes(file));
        Check(!onDisk.Contains(Password(first)) && !onDisk.Contains(issuer.Verifier));

        clock.Now = clock.Now.AddMinutes(2);
        await service.Refresh(ct);
        Check(issuer.Active[User(first)] == clock.Now.AddMinutes(5));
        using (var restarted = Service(new Grants(file)))
        {
            var again = await Request(student,prod,gateway:restarted);
            Check(User(again) == User(first) && Password(again) == Password(first));
            Check(again.GetProperty("expiresAt").GetDateTimeOffset() == expires);
        }
        await Grant(other,prod,"read");
        var different = await Request(other,prod);
        Check(User(different) != User(first) && Password(different) != Password(first));
        await Grant(other,prod,null);
        Check(!issuer.Active.ContainsKey(User(different)) && issuer.Active.ContainsKey(User(first)));

        // Team elevation must not turn a previously shared reader password into an editor.
        Team? team = null;
        await service.Mutate(() => team = grants.SaveTeam(
            new(null,0,"Studiehold",[student],[new("prod","edit")]),admin,new HashSet<Guid>{student},targets),ct);
        var elevated = await Request(student,prod);
        Check(User(elevated) != User(first) && Password(elevated) != Password(first));
        Check(elevated.GetProperty("canEdit").GetBoolean());
        await service.Mutate(() => grants.DeleteTeam(team!.Id,team.Version,admin),ct);
        Check(issuer.Disabled.Contains(User(elevated)) && issuer.Active.ContainsKey(User(first)));

        // Removing the project must disable its editor login even if a direct reader invitation remains.
        var projectTeam = grants.SaveTeam(new(null, 0, "Projektgruppe", [student], []),
            admin, new HashSet<Guid> { student }, targets);
        Project? project = null;
        await service.Mutate(() => project = grants.SaveProject(new(null, "Projekt", 0, null,
            [projectTeam.Id], ["prod"], [new(projectTeam.Id, "prod", "edit")], []), admin, targets), ct);
        var projectLogin = await Request(student, prod);
        Check(projectLogin.GetProperty("canEdit").GetBoolean() && issuer.Active.ContainsKey(User(projectLogin)));
        Check(Password(projectLogin) != Password(elevated));
        await service.Mutate(() => grants.DeleteProject(project!.Id, project.Version, admin), ct);
        Check(!issuer.Active.ContainsKey(User(projectLogin)) && issuer.Active.ContainsKey(User(first)));
        Check(User(await Request(student, prod)) == User(first));

        clock.Now = expires.AddMinutes(-1);
        await service.Refresh(ct);
        Check(issuer.Active[User(first)] == expires);
        clock.Now = expires;
        await service.Refresh(ct);
        Check(!issuer.Active.ContainsKey(User(first)) && grants.Personal().Count == 0);
        var rotated = await Request(student,prod);
        Check(Password(rotated) != Password(first));
        issuer.Offline = true;
        await service.Refresh(ct);
        Check(grants.Personal().Single().Nonce != null);
        await Grant(student,prod,null);
        Check(grants.Personal().Single().Nonce == null);
        await Request(student,prod,status:403);
        issuer.Offline = false;
        await service.Refresh(ct);
        Check(grants.Personal().Count == 0 && !issuer.Active.ContainsKey(User(rotated)));
        await Grant(student,prod,"read");
        var reissued = await Request(student,prod);
        Check(Password(rotated) != Password(reissued));
        await Grant(student,prod,null);

        var privileged = await Request(admin,dev,true);
        Check(privileged.GetProperty("canEdit").GetBoolean());
        await service.Observe(admin,false,ct);
        Check(issuer.Disabled.Contains(User(privileged)));
        await Request(admin,dev,status:403);

        await Grant(student,lab,"edit");
        var booking = await Request(student,lab);
        issuer.Reject = true;
        await service.Refresh(ct);
        Check(issuer.Disabled.Contains(User(booking)) && grants.Personal().Count == 0);
        await Request(student,lab,status:403);
        issuer.Reject = false;
        issuer.Offline = true;
        await Request(student,lab,status:503);
        Check(grants.Personal().Single().Nonce == null);
        issuer.Offline = false;
        await service.Refresh(ct);
        Check(grants.Personal().Count == 0);

        issuer.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var issuance = Request(student,lab);
        var revoke = Grant(student,lab,null);
        Check(!revoke.IsCompleted);
        issuer.Hold.SetResult();
        await Task.WhenAll(issuance,revoke);
        Check(issuer.Active.Count == 0 && grants.Personal().Count == 0);
        return passed;
    }
}
