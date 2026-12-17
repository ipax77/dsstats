export async function shareLink(url, copy) {
    try {
        if (!copy && navigator.share) {
            await navigator.share({ url });
            return "shared";
        }
        if (copy && navigator.clipboard?.writeText) {
            await navigator.clipboard.writeText(url);
            return "copied";
        }
    } catch (error) {
        if (error.name === "AbortError") return "cancelled";
    }
    return "manual";
}
