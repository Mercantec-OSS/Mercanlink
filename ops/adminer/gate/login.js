(async () => {
    const {issuer, client} = document.body.dataset;
    const redirect = location.origin + "/auth/callback";
    const encode = bytes => btoa(String.fromCharCode(...new Uint8Array(bytes)))
        .replaceAll("+","-").replaceAll("/","_").replaceAll("=","");
    const nonce = () => encode(crypto.getRandomValues(new Uint8Array(32)));
    if (location.pathname !== "/auth/callback") {
        const verifier = nonce(), state = nonce();
        const admin = location.pathname === "/admin";
        const search = new URLSearchParams(location.search);
        const db = search.get("db");
        const teams = admin && search.get("view") === "teams";
        const view = !admin ? search.get("view") : null;
        const team = teams || view === "projects" ? search.get("team") : null;
        const project = view === "projects" ? search.get("project") : null;
        sessionStorage.setItem("ml-login", JSON.stringify({state, verifier, admin, db, teams, team, view, project}));
        const challenge = encode(await crypto.subtle.digest("SHA-256",new TextEncoder().encode(verifier)));
        location.replace(issuer + "/oauth/authorize?" + new URLSearchParams({
            client_id: client, redirect_uri: redirect, response_type: "code", scope: "openid profile",
            state, code_challenge: challenge, code_challenge_method: "S256"
        }));
        return;
    }
    const query = new URLSearchParams(location.search);
    history.replaceState(null,"","/auth/callback");
    const pending = JSON.parse(sessionStorage.getItem("ml-login"));
    sessionStorage.removeItem("ml-login");
    if (!pending || !query.get("code") || query.get("state") !== pending.state) throw Error();
    const response = await fetch(issuer + "/oauth/token", {
        method:"POST", body:new URLSearchParams({
            grant_type:"authorization_code", client_id:client, redirect_uri:redirect,
            code:query.get("code"), code_verifier:pending.verifier
        })
    });
    if (!response.ok) throw Error();
    const token = (await response.json()).access_token;
    if (!token || !(await fetch("/auth/session",{method:"POST",headers:{Authorization:"Bearer "+token}})).ok)
        throw Error();
    // Reconstruct only known local routes, never an arbitrary redirect.
    const filter = new URLSearchParams();
    if (pending.teams === true || pending.view === "projects") {
        filter.set("view",pending.teams === true ? "teams" : "projects");
        if (/^(?:new|[a-f0-9-]{36})$/.test(pending.team ?? "")) filter.set("team",pending.team);
        if (pending.view === "projects" && /^(?:new|[a-f0-9-]{36})$/.test(pending.project ?? ""))
            filter.set("project",pending.project);
    } else if (pending.view === "databases") filter.set("view","databases");
    if (/^[a-z0-9-]{1,63}$/.test(pending.db ?? "")) filter.set("db",pending.db);
    location.replace((pending.admin === true ? "/admin" : "/") + (filter.size ? "?" + filter : ""));
})().catch(() => {
    document.getElementById("status").textContent="Login mislykkedes. ";
    document.querySelector("a").hidden=false;
});
