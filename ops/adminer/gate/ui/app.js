"use strict";

const $ = id => document.getElementById(id);
const adminPage = location.pathname.replace(/\/$/, "") === "/admin";
const params = new URLSearchParams(location.search);
let me, grants = [], matches = [], searchTimer, searchRequest, saving = false;

function el(tag, text, className) {
    const node = document.createElement(tag);
    if (text != null) node.textContent = text;
    if (className) node.className = className;
    return node;
}

function databaseUrl(db) {
    return "/db/" + encodeURIComponent(db.id) + "/";
}

function filterUrl(key, value) {
    const url = new URL(location.href);
    if (value) url.searchParams.set(key, value);
    else url.searchParams.delete(key);
    history.replaceState(null, "", url);
}

async function api(url, body, signal) {
    const headers = { "X-Portal": "1" };
    const options = { headers, signal, cache: "no-store" };
    if (body !== undefined) {
        options.method = "POST";
        headers["Content-Type"] = "application/json";
        options.body = JSON.stringify(body);
    }
    const response = await fetch(url, options);
    if (response.status === 401 || response.redirected) {
        location.replace("/");
        throw new Error("Sessionen er udløbet. Log ind igen.");
    }
    if (!response.ok) {
        const problem = await response.json().catch(() => null);
        throw new Error(problem?.error || (response.status === 403 ?
            "Du har ikke adgang til denne handling." : "Der opstod en fejl. Prøv igen."));
    }
    return response.status === 204 ? null : response.json();
}

function showError(error) {
    $("status").textContent = error instanceof TypeError ?
        "Kunne ikke hente data. Tjek forbindelsen og prøv igen." : error.message;
}

$("logout").addEventListener("click", async () => {
    $("logout").disabled = true;
    try {
        await api("/auth/logout", {});
        location.replace("/signed-out");
    } catch (error) {
        showError(error);
        $("logout").disabled = false;
    }
});

function renderCatalog() {
    const text = $("filter").value.trim().toLocaleLowerCase("da");
    const rows = me.databases.filter(db =>
        [db.name, db.database, db.host, db.port, db.access].join(" ").toLocaleLowerCase("da").includes(text));
    $("rows").replaceChildren(...rows.map(db => {
        const row = el("tr");
        const title = el("th", db.name);
        title.scope = "row";
        title.append(el("code", db.database));
        const address = el("td", db.host);
        address.append(el("code", "Port " + db.port));
        const access = el("td", db.access);
        const actions = el("td", null, "actions");
        if (me.admin) {
            const manage = el("a", "Adgang");
            manage.href = "/admin?db=" + encodeURIComponent(db.id);
            manage.setAttribute("aria-label", "Administrer adgang til " + db.name);
            actions.append(manage);
        }
        const open = el("a", "Åbn", "action");
        open.href = databaseUrl(db);
        open.setAttribute("aria-label", "Åbn " + db.name + " i Adminer");
        actions.append(open);
        row.append(title, address, access, actions);
        return row;
    }));
    $("rows").closest("table").hidden = !rows.length;
    $("noRows").hidden = !!rows.length;
    $("noRows").textContent = rows.length ? "" : me.databases.length ?
        "Ingen databaser matcher søgningen. Prøv et andet navn eller portnummer." :
        "Du har endnu ikke adgang til nogen databaser. Kontakt en administrator.";
}

function database() {
    return me.databases.find(db => db.id === $("target").value);
}

function personRow(user, current, grant) {
    const id = grant ? user.id : user.userId;
    const label = user.displayName || user.email || id;
    const row = el("li");
    const identity = el("div", label);
    if (user.email && user.email !== label) identity.append(el("small", user.email));
    row.append(identity);
    if (grant && current.some(g => g.userId === id)) {
        row.append(el("span", "Har adgang", "muted"));
    } else {
        const button = el("button", grant ? "Giv adgang" : "Fjern", grant ? "action" : "remove");
        button.type = "button";
        button.disabled = saving;
        button.setAttribute("aria-label", (grant ? "Giv adgang til " : "Fjern adgang for ") + label);
        button.addEventListener("click", () => changeAccess(id, label, grant));
        row.append(button);
    }
    return row;
}

function renderGrants() {
    const db = database();
    const current = grants.filter(g => g.databaseId === db.id);
    $("level").textContent = db.access;
    $("open").href = databaseUrl(db);
    $("people").replaceChildren(...current.map(user => personRow(user, current, false)));
    $("noPeople").hidden = current.length > 0;
    $("results").replaceChildren(...matches.map(user => personRow(user, current, true)));
}

async function changeAccess(userId, label, grant) {
    const db = database();
    if (saving || (!grant && !confirm("Fjern adgangen til " + db.name + " for " + label + "?"))) return;
    saving = true;
    $("status").textContent = "";
    $("notice").textContent = "Gemmer ændringen…";
    $("permissions").querySelectorAll("button, select, input").forEach(control => control.disabled = true);
    let committed = false;
    try {
        await api("/api/grants", { databaseId: db.id, userId, grant });
        committed = true;
        grants = await api("/api/grants");
        $("notice").textContent = grant ? label + " har nu adgang til " + db.name + "." :
            "Adgangen til " + db.name + " er fjernet for " + label + ".";
    } catch (error) {
        $("notice").textContent = "";
        if (committed) {
            $("permissions").hidden = true;
            return retryPage("Ændringen er gemt. Hent listen igen for at se den.");
        }
        showError(error);
    } finally {
        saving = false;
        $("permissions").querySelectorAll("button, select, input").forEach(control => control.disabled = false);
        renderGrants();
        if (!$("permissions").hidden) (grant ? $("query") : $("peopleTitle")).focus();
    }
}

function search() {
    clearTimeout(searchTimer);
    searchRequest?.abort();
    matches = [];
    $("results").replaceChildren();
    const q = $("query").value.trim();
    if (q.length < 2) {
        $("hint").textContent = "Skriv mindst to tegn.";
        return;
    }
    $("hint").textContent = "Søger i Mercantec Auth…";
    const controller = new AbortController();
    searchRequest = controller;
    searchTimer = setTimeout(async () => {
        try {
            const users = await api("/api/users?q=" + encodeURIComponent(q), undefined, controller.signal);
            if (controller.signal.aborted) return;
            matches = users;
            $("hint").textContent = matches.length ? "" : "Ingen brugere fundet. Prøv en anden søgning.";
            renderGrants();
        } catch (error) {
            if (!controller.signal.aborted)
                $("hint").textContent = error instanceof TypeError ? "Søgning mislykkedes. Prøv igen." : error.message;
        }
    }, 250);
}

function retryPage(message) {
    const link = el("a", "Hent igen");
    link.href = location.href;
    $("status").replaceChildren(message + " ", link);
    link.focus();
}

async function start() {
    try {
        me = await api("/api/me");
        if (me.labUnavailable)
            $("status").textContent = "Ingen aktive Lab-databaser fundet. Kontrollér Lab-forbindelsen, hvis der mangler en booking.";
        $("name").textContent = me.name;
        $("admin").hidden = !me.admin;
        $("logout").disabled = false;
        if (adminPage && !me.admin) {
            location.replace("/");
            return;
        }
        $(adminPage ? "admin" : "home").setAttribute("aria-current", "page");
        if (adminPage) {
            document.title = "Adgang | Mercanlink";
            if (!me.databases.length) throw new Error("Der er ingen databaser at administrere.");
            grants = await api("/api/grants");
            for (const db of me.databases)
                $("target").add(new Option(db.name + " (" + db.port + ")", db.id));
            if (me.databases.some(db => db.id === params.get("db"))) $("target").value = params.get("db");
            $("target").addEventListener("change", () => {
                filterUrl("db", $("target").value);
                $("status").textContent = $("notice").textContent = "";
                renderGrants();
            });
            $("query").addEventListener("input", search);
            renderGrants();
            $("permissions").hidden = false;
        } else {
            $("filter").value = params.get("q") || "";
            $("filter").addEventListener("input", () => {
                filterUrl("q", $("filter").value);
                renderCatalog();
            });
            renderCatalog();
            $("catalog").hidden = false;
        }
    } catch (error) {
        showError(error);
        retryPage($("status").textContent);
    } finally {
        $("loading").hidden = true;
    }
}

window.addEventListener("pageshow", event => {
    if (event.persisted) location.reload();
});
start();
