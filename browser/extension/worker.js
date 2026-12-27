import { defaults, directUrl, downloadMessage, matches, contactKunai } from "./rules.mjs";

const menu = "kunai-download";
chrome.runtime.onInstalled.addListener(() => {
    chrome.contextMenus.removeAll(() => chrome.contextMenus.create({
        id: menu,
        title: chrome.i18n.getMessage("download"),
        contexts: ["link"],
        targetUrlPatterns: ["http://*/*", "https://*/*"]
    }));
});

async function report(outcome) {
    const accepted = outcome === "queued";
    await chrome.storage.session.set({ accepted, outcome });
    await chrome.action.setBadgeText({ text: accepted ? "" : "!" });
    await chrome.action.setTitle({ title: chrome.i18n.getMessage(outcome) });
}

async function send(raw, source, rules) {
    const url = directUrl(raw);
    let outcome = "failed";
    if (url) {
        try {
            const message = await downloadMessage(url, source, rules);
            outcome = await contactKunai(message);
        } catch {
            outcome = "cookieError";
        }
    }
    void report(outcome);
    return outcome === "queued";
}

chrome.contextMenus.onClicked.addListener((info, tab) => {
    if (info.menuItemId === menu && !tab?.incognito) {
        void chrome.storage.local.get(defaults).then(rules =>
            send(info.linkUrl, info.linkUrl, rules)).catch(() => report("failed"));
    }
});

async function intercept(item) {
    const rules = await chrome.storage.local.get(defaults);
    if (!matches(item, rules)) return;
    if (await send(item.finalUrl || item.url, item.url, rules))
        await chrome.downloads.cancel(item.id);
}

// The browser won't finish the download until suggest() is called. It keeps its original
// filename and continues normally if Kunai declines, times out or isn't installed.
chrome.downloads.onDeterminingFilename.addListener((item, suggest) => {
    intercept(item).catch(() => report("failed")).finally(() => suggest());
    return true;
});
