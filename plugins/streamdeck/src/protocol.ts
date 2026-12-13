export const PIPE_PATH = String.raw`\\.\pipe\ToppingEnhanced.StreamDeck.v1`;

export const actionNames = ["volume", "mute", "select", "meter", "gate", "window", "infobar"] as const;
export type ActionName = typeof actionNames[number];

export const channelIcons = ["mic", "chat", "game", "music", "browser", "system", "speaker", "broadcast", "dac", "channel"] as const;
export type ChannelIcon = typeof channelIcons[number];

export type Settings = {
    target?: string;
    mode?: string;
    value?: number;
    step?: number;
    pressedStep?: number;
    resetDb?: number;
    meter?: boolean;
    showName?: boolean;
    showDb?: boolean;
    repeat?: boolean;
    displayMode?: "auto" | "compact" | "detail";
    icon?: "auto" | ChannelIcon;
    alias?: string;
};

export type DeckTarget = {
    id: string;
    name: string;
    available: boolean;
    writable: boolean;
    db?: number | null;
    muted?: boolean | null;
    off?: boolean | null;
    minDb?: number | null;
    maxDb?: number | null;
    peak: number | null;
    peakL?: number | null;
    peakR?: number | null;
    enabled?: boolean | null;
};

export type MixerState = {
    online: boolean;
    locked: boolean;
    targets: DeckTarget[];
};

export type Operation = "adjust" | "set" | "toggleMute" | "mute" | "toggleGate" | "gate" | "show" | "hide" | "snapshot";
export type Request = { op: Operation; target?: string; value?: number | boolean };
export type Result = { ok: boolean; error?: string };

export function integerSetting(value: unknown, fallback: number, min: number, max: number): number {
    return typeof value === "number" && Number.isSafeInteger(value) ? Math.max(min, Math.min(max, value)) : fallback;
}

export function keyVolumeAmount(settings: Settings): number {
    return settings.mode === "set" ? integerSetting(settings.value, 0, -120, 24) : integerSetting(settings.value, 1, 1, 60);
}

export function localAlias(value: unknown): string | undefined {
    if (typeof value !== "string") return;
    const cleaned = value.replace(/[\x00-\x1f\x7f]/g, " ").trim();
    return cleaned ? Array.from(cleaned).slice(0, 24).join("") : undefined;
}

export function record(value: unknown): value is Record<string, unknown> {
    return typeof value === "object" && value !== null && !Array.isArray(value);
}

export function isTargetId(value: unknown): value is string {
    return typeof value === "string" &&
        /^(?:stream|(?:virtual|loopback|send):(?:[0-9]|1[01])|bus:[0-3]|input:[0-2]|(?:output|hwloop):[0-2](?::[lr])?|gate:(?:headphones|trs|aux))$/.test(value);
}

const optionalNumber = (value: unknown): value is number | null | undefined =>
    value == null || (typeof value === "number" && Number.isFinite(value));
const optionalBool = (value: unknown): value is boolean | null | undefined =>
    value == null || typeof value === "boolean";

function readTarget(value: unknown): DeckTarget | null {
    if (!record(value)) return null;
    const { id, name, available, writable, db, muted, off, minDb, maxDb, peak, peakL, peakR, enabled } = value;
    if (!isTargetId(id) || typeof name !== "string" || name.length > 256 ||
        typeof available !== "boolean" || typeof writable !== "boolean" ||
        !optionalNumber(db) || !optionalNumber(minDb) || !optionalNumber(maxDb) || !optionalNumber(peak) ||
        !optionalNumber(peakL) || !optionalNumber(peakR) ||
        !optionalBool(muted) || !optionalBool(off) || !optionalBool(enabled) ||
        (minDb != null && maxDb != null && minDb > maxDb)) return null;
    return { id, name, available, writable, db, muted, off, minDb, maxDb, peak: peak ?? null, peakL, peakR, enabled };
}

export function supportsAction(action: ActionName, target: DeckTarget): boolean {
    if (action === "select") return true;
    const gate = target.id.startsWith("gate:");
    if (action === "gate") return gate && typeof target.enabled === "boolean";
    if (gate) return false;
    if (action === "mute") return typeof target.muted === "boolean";
    if (action === "volume")
        return target.minDb != null && target.maxDb != null && Math.ceil(target.minDb) <= Math.floor(target.maxDb);
    return action === "meter" || action === "infobar";
}

export function readState(value: Record<string, unknown>): MixerState | null {
    if (typeof value.online !== "boolean" || typeof value.locked !== "boolean" ||
        !Array.isArray(value.targets) || value.targets.length > 65) return null;
    const targets: DeckTarget[] = [];
    const ids = new Set<string>();
    for (const raw of value.targets) {
        const target = readTarget(raw);
        if (!target || ids.has(target.id)) return null;
        ids.add(target.id);
        targets.push(target);
    }
    return { online: value.online, locked: value.locked, targets };
}

export function validRequest(request: Request): boolean {
    const { op, target, value } = request;
    if (op === "show" || op === "hide" || op === "snapshot") return target === undefined && value === undefined;
    if (!isTargetId(target)) return false;
    const gate = target.startsWith("gate:");
    if (op === "gate") return gate && typeof value === "boolean";
    if (op === "toggleGate") return gate && value === undefined;
    if (gate) return false;
    if (op === "toggleMute") return value === undefined;
    if (op === "mute") return typeof value === "boolean";
    if (typeof value !== "number" || !Number.isInteger(value) || Math.abs(value) > 120) return false;
    return op === "set" || (op === "adjust" && value !== 0);
}
