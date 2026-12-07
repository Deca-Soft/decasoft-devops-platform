export function browserTimeZone() {
    return Intl.DateTimeFormat().resolvedOptions().timeZone ?? null;
}
