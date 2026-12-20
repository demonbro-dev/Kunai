import { defaults, directUrl, matches } from "./rules.mjs";

const menu = "kunai-download";
chrome.runtime.onInstalled.addListener(() => {
    chrome.contextMenus.removeAll(() => chrome.contextMenus.create({
        id: menu,
        title: chrome.i18n.getMessage("download"),
        contexts: ["link"],
        targetUrlPatterns: ["http://*/*", "https://*/*"]
    }));
});

async function report(accepted) {
    await chrome.storage.session.set({ accepted });
    await chrome.action.setBadgeText({ text: accepted ? "" : "!" });
    await chrome.action.setTitle({ title: chrome.i18n.getMessage(accepted ? "queued" : "failed") });
}

async function send(raw) {
    const url = directUrl(raw);
    let accepted = false;
    let timer;
    try {
        if (url) {
            // A stuck host process must not leave Chrome waiting for a filename indefinitely.
            const reply = await Promise.race([
                chrome.runtime.sendNativeMessage("dev.skarledd.kunai", { url: url.href }),
                new Promise(resolve => { timer = setTimeout(resolve, 12000); })
            ]);
            accepted = reply?.accepted === true;
        }
    } catch {
        // The native host can be absent or the desktop app unavailable.
    } finally {
        clearTimeout(timer);
    }
    void report(accepted);
    return accepted;
}

chrome.contextMenus.onClicked.addListener((info, tab) => {
    if (info.menuItemId === menu && !tab?.incognito) void send(info.linkUrl);
});

async function intercept(item) {
    const rules = await chrome.storage.local.get(defaults);
    if (!matches(item, rules)) return;
    if (await send(item.finalUrl || item.url))
        await chrome.downloads.cancel(item.id);
}

// The browser won't finish the download until suggest() is called. It keeps its original
// filename and continues normally if Kunai declines, times out or isn't installed.
chrome.downloads.onDeterminingFilename.addListener((item, suggest) => {
    intercept(item).catch(() => report(false)).finally(() => suggest());
    return true;
});
