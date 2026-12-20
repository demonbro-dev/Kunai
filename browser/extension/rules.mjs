export const defaults = { enabled: false, minMiB: 0, types: "", domains: "" };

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
