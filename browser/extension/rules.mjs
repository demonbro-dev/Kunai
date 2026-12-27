export const defaults = { enabled: false, minMiB: 0, types: "", domains: "", shareCookies: false, cookieSites: [] };

export function directUrl(raw) {
    try {
        const parsed = new URL(raw);
        if (!["https:", "http:"].includes(parsed.protocol) || parsed.username || parsed.password)
            return null;
        parsed.hash = "";
        return parsed;
    } catch {
        return null;
    }
}

function list(text) {
    return text.toLowerCase().split(/[\s,，]+/).filter(Boolean);
}

export function matches(item, rules) {
    if (!rules.enabled || item.incognito || item.byExtensionId || item.paused ||
        item.state !== "in_progress" || item.danger !== "safe")
        return false;

    const url = directUrl(item.finalUrl || item.url);
    const source = directUrl(item.url);
    if (!url || !source) return false;
    if (rules.minMiB > 0 && !(item.totalBytes >= rules.minMiB * 1024 * 1024))
        return false;

    const types = list(rules.types);
    const filename = (item.filename || url.pathname).toLowerCase();
    if (types.length && !types.some(type => filename.endsWith("." + type.replace(/^\./, ""))))
        return false;

    const hosts = list(rules.domains);
    // Check both sides of a redirect so an unlisted server can't inherit a trusted rule.
    return hosts.length === 0 || [source.hostname, url.hostname].every(host =>
        hosts.some(domain => host === domain || host.endsWith("." + domain)));
}

export function cookieSite(input) {
    const name = input.trim();
    if (!name || /[\s*\/\\:@?#%]/.test(name)) return null;
    const host = directUrl("https://" + name)?.hostname;
    return host && !host.endsWith(".") && !host.includes("..") ? host : null;
}

export function sitePermission(host) {
    return { permissions: ["cookies"], origins: ["https://" + host + "/*"] };
}

export async function downloadMessage(url, source, rules) {
    const message = { url: url.href };
    if (!rules.shareCookies || url.protocol !== "https:" || url.port ||
        !rules.cookieSites?.includes(url.hostname) || directUrl(source)?.origin !== url.origin)
        return message;

    // Check the current browser grant as well as the saved preference. Site access
    // can be revoked outside the popup. Never retry a failed lookup without credentials.
    if (!await chrome.permissions.contains(sitePermission(url.hostname)))
        throw new Error("Site permission missing");

    const cookies = await chrome.cookies.getAll({ url: url.href });
    if (cookies.length) {
        const header = cookies.map(({ name, value }) => {
            if (!name || /[;=\s]/.test(name) || value.includes(";"))
                throw new Error("Invalid cookie");
            return name + "=" + value;
        }).join("; ");
        if (header.length > 16384 || /[^\x20-\x7e]/.test(header))
            throw new Error("Unsupported cookie header");
        message.cookie = header;
    }
    return message;
}

export async function contactKunai(message, timeout = 12000) {
    if (new TextEncoder().encode(JSON.stringify(message)).length > 32768)
        return "tooLarge";

    let timer;
    try {
        const reply = await Promise.race([
            chrome.runtime.sendNativeMessage("dev.skarledd.kunai", message),
            new Promise(resolve => { timer = setTimeout(resolve, timeout); })
        ]);
        if (reply?.accepted === true) return message.ping ? "connected" : "queued";
        if (!reply || reply.error === "unavailable") return "unavailable";
        return message.ping ? "upgrade" : "declined";
    } catch {
        return "hostMissing";
    } finally {
        clearTimeout(timer);
    }
}
