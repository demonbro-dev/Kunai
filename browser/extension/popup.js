import { defaults, cookieSite, sitePermission, contactKunai } from "./rules.mjs";

const text = key => chrome.i18n.getMessage(key);
document.documentElement.lang = chrome.i18n.getUILanguage();
document.querySelectorAll("[data-text]").forEach(el => el.textContent = text(el.dataset.text));

const form = document.querySelector("form");
const enabled = document.querySelector("#enabled");
const fields = document.querySelector("fieldset");
const submit = form.querySelector("button");
const status = document.querySelector("#status");
const { accepted, outcome } = await chrome.storage.session.get(["accepted", "outcome"]);
status.textContent = text(outcome || (accepted === undefined ? "intro" : accepted ? "queued" : "failed"));
const connection = document.querySelector("#connection");
const test = document.querySelector("#test");
test.onclick = async () => {
    test.disabled = true;
    connection.textContent = text("testing");
    connection.textContent = text(await contactKunai({ ping: true }));
    test.disabled = false;
};
status.classList.toggle("error", accepted === false);

const rules = await chrome.storage.local.get(defaults);
enabled.checked = rules.enabled;
fields.disabled = !enabled.checked;
for (const id of ["minMiB", "types", "domains"])
    document.getElementById(id).value = rules[id];

form.oninput = () => {
    fields.disabled = !enabled.checked;
    submit.disabled = false;
    submit.textContent = text("save");
};
form.onsubmit = async event => {
    event.preventDefault();
    await chrome.storage.local.set({
        enabled: enabled.checked,
        minMiB: document.querySelector("#minMiB").valueAsNumber || 0,
        types: document.querySelector("#types").value.trim(),
        domains: document.querySelector("#domains").value.trim()
    });
    submit.disabled = true;
    submit.textContent = text("saved");
};

const share = document.querySelector("#share");
const grant = document.querySelector("#grant");
const site = document.querySelector("#site");
const sites = document.querySelector("#sites");
const notice = document.querySelector("#notice");
share.checked = rules.shareCookies;
grant.querySelector("fieldset").disabled = !share.checked;

share.onchange = async () => {
    grant.querySelector("fieldset").disabled = !share.checked;
    await chrome.storage.local.set({ shareCookies: share.checked });
};

async function updateSites(hosts) {
    await chrome.storage.local.set({ cookieSites: hosts });
    rules.cookieSites = hosts;
    renderSites();
}

function renderSites() {
    sites.replaceChildren();
    for (const host of rules.cookieSites) {
        const row = document.createElement("li");
        const label = document.createElement("span");
        const remove = document.createElement("button");
        row.className = "row";
        label.textContent = host;
        remove.textContent = text("remove");
        remove.setAttribute("aria-label", text("remove") + " " + host);
        remove.onclick = async () => {
            await updateSites(rules.cookieSites.filter(name => name !== host));
            const permission = sitePermission(host);
            if (rules.cookieSites.length) delete permission.permissions;
            await chrome.permissions.remove(permission);
            notice.textContent = "";
        };
        row.append(label, remove);
        sites.append(row);
    }
}

grant.onsubmit = async event => {
    event.preventDefault();
    const host = cookieSite(site.value);
    if (!host || !share.checked) {
        notice.textContent = text("invalid");
        return;
    }
    try {
        if (await chrome.permissions.request(sitePermission(host))) {
            await updateSites([...new Set([...rules.cookieSites, host])]);
            site.value = "";
            notice.textContent = text("saved");
            return;
        }
    } catch {
        // Browser policies can deny an optional permission without showing a prompt.
    }
    notice.textContent = text("denied");
};
renderSites();
