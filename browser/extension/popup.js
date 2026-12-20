import { defaults } from "./rules.mjs";

const text = key => chrome.i18n.getMessage(key);
document.documentElement.lang = chrome.i18n.getUILanguage();
document.querySelectorAll("[data-text]").forEach(el => el.textContent = text(el.dataset.text));

const form = document.querySelector("form");
const enabled = document.querySelector("#enabled");
const fields = document.querySelector("fieldset");
const submit = document.querySelector("button");
const status = document.querySelector("#status");
const { accepted } = await chrome.storage.session.get("accepted");
status.textContent = text(accepted === undefined ? "intro" : accepted ? "queued" : "failed");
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
