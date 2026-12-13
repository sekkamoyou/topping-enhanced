import { drawIcon, channelIcon } from "./icons.ts";
import type { Icon } from "./icons.ts";
import { keyVolumeAmount, localAlias, supportsAction } from "./protocol.ts";
import type { ActionName, DeckTarget, MixerState, Settings } from "./protocol.ts";

export type DeckLanguage = "en" | "ko";
export type DialFeedback = { title: string; value: string; indicator: number; icon: string };
export type InfobarFeedback = { canvas: string };
type Level = number | null;
type MeterLevels = { mono: Level } | { left: Level; right: Level };
type Caption = { title: string; side?: "L" | "R" };
type FaceState = "ready" | "choose" | "offline" | "unavailable" | "locked" | "readOnly";
export type Face = Caption & {
    action: ActionName;
    detail: string;
    status: string;
    control: string;
    color: string;
    state: FaceState;
    icon: Icon;
    compact: boolean;
    selected: boolean;
    muted: boolean;
    muteLabel: string;
    boost: boolean;
    level: Level;
    meters?: MeterLevels;
};
type DisplayContext = { compact?: boolean; alias?: string };
const messages = {
    en: {
        volume: "Volume", mute: "Mute", select: "Select", meter: "Level", gate: "Output", window: "Mixer", infobar: "Mixer",
        show: "Show mixer", hide: "Hide mixer", on: "On", off: "Off", muted: "MUTED", selected: "Selected",
        choose: "Pick target", offline: "Offline", unavailable: "Unavailable", locked: "Locked", readOnly: "Read only",
        ready: "Ready", noSignal: "—", playback: "Playback", loopback: "Loopback", output: "Output", input: "Input",
        send: "Stream send", bus: "Playback bus", stream: "Stream Mix", level: "Level",
    },
    ko: {
        volume: "볼륨", mute: "음소거", select: "선택", meter: "레벨", gate: "출력", window: "믹서", infobar: "믹서",
        show: "믹서 표시", hide: "믹서 숨기기", on: "켜짐", off: "꺼짐", muted: "음소거", selected: "선택됨",
        choose: "채널 선택", offline: "오프라인", unavailable: "사용 불가", locked: "잠김", readOnly: "읽기 전용",
        ready: "준비됨", noSignal: "—", playback: "재생", loopback: "루프백", output: "출력", input: "입력",
        send: "스트림 전송", bus: "재생 버스", stream: "Stream Mix", level: "레벨",
    },
} as const;

const rgb = {
    background: "#15181b", white: "#ffffff", quiet: "#a0a9ad", mint: "#85efd7", ink: "#082521",
    red: "#ce303d", pink: "#ff717c", amber: "#ffbe65", amberInk: "#744000",
    meterGreen: "#56dba0", meterYellow: "#f4d35e", track: "#293337",
};
const pair = (index: number) => `${index * 2 + 1}/${index * 2 + 2}`;

export function hardwareTarget(id: string): boolean {
    return /^(?:input|output|hwloop|gate):/.test(id);
}

function targetName(id: string | undefined, language: DeckLanguage, targets: readonly DeckTarget[]): string {
    if (!id) return messages[language].choose;
    const exact = targets.find(target => target.id === id)?.name;
    if (exact) return exact;
    const [kind, slot, side] = id.split(":");
    const n = Number(slot);
    if (side) return targetName(`${kind}:${slot}`, language, targets);
    switch (kind) {
        case "virtual": return `Virt Out ${pair(n)}`;
        case "loopback": return `Virt In ${pair(n)}`;
        case "send": return `${messages[language].send} ${pair(n)}`;
        case "bus": return `Playback ${pair(n)}`;
        case "stream": return "Stream Mix";
        case "input": return ["Analog IN 1", "Analog IN 2", "Mobile IN"][n] ?? id;
        case "output": return ["Output 1+2", "Mobile OUT", "SPDIF OUT"][n] ?? id;
        case "hwloop": return `Loopback ${pair(n).replace("/", "+")}`;
        case "gate": return slot === "headphones" ? (language === "ko" ? "헤드폰" : "Headphones") : slot.toUpperCase();
        default: return id;
    }
}

function sideOf(id: string | undefined): Caption["side"] {
    return id?.endsWith(":l") ? "L" : id?.endsWith(":r") ? "R" : undefined;
}

function abbreviate(name: string): string {
    return name.replace(/^Virt Out (\d+\/\d+)$/i, "V$1")
        .replace(/^Virt In (\d+\/\d+)$/i, "In $1")
        .replace(/^Playback (\d+\/\d+)$/i, "P$1")
        .replace(/^Loopback (\d+[+/]\d+)$/i, "LB$1");
}

function captionFor(name: string, id: string | undefined, alias?: string): Caption {
    const side = sideOf(id);
    const clean = side ? name.replace(/ · [LR]$/, "") : name;
    return { title: alias ?? abbreviate(clean), side };
}

// Quantize measured levels for cache reuse. Keep missing channels distinct from silence.
function meter(peak: number | null | undefined): Level {
    return peak == null ? null : Math.max(0, Math.min(100, Math.floor((peak + 60) / 3) * 5));
}

function meterLevels(target: DeckTarget | undefined): MeterLevels | undefined {
    if (!target) return;
    if (target.peakL != null || target.peakR != null) return { left: meter(target.peakL), right: meter(target.peakR) };
    if (target.peak != null) return { mono: meter(target.peak) };
}

function formatDb(db: number): string {
    const rounded = Math.round(db);
    return `${rounded > 0 ? "+" : ""}${rounded} dB`;
}

function displayState(action: ActionName, id: string | undefined, state: MixerState | null, target: DeckTarget | undefined): FaceState {
    if (action === "window") return state ? "ready" : "offline";
    if (id === undefined) return state?.online ? "choose" : "offline";
    if (!state?.online) return "offline";
    if (!target?.available || !supportsAction(action, target)) return "unavailable";
    if (state.locked && hardwareTarget(id)) return "locked";
    return !target.writable && action !== "meter" && action !== "select" && action !== "infobar" ? "readOnly" : "ready";
}

export function faceFor(
    action: ActionName, settings: Settings, id: string | undefined, selected: boolean,
    state: MixerState | null, language: DeckLanguage, dial = false, context: DisplayContext = {},
): Face {
    const labels = messages[language];
    const targets = state?.targets ?? [];
    const target = targets.find(row => row.id === id);
    const condition = displayState(action, id, state, target);
    const compact = !dial && (settings.displayMode === "compact" || (settings.displayMode !== "detail" && context.compact === true));
    const available = condition === "ready" || condition === "locked" || condition === "readOnly";
    const name = targetName(id, language, targets);
    const alias = action === "select" ? localAlias(settings.alias) : context.alias;
    const title = action === "window" ? labels[settings.mode === "hide" ? "hide" : "show"]
        : settings.showName === false || !id && action !== "select" ? labels[action] : name;
    const caption = captionFor(title, id, settings.showName === false ? undefined : alias);
    const muted = available && target?.muted === true;
    const boost = available && !muted && !target?.off && (target?.db ?? 0) > 0;
    const attached = selected && available;
    const status = condition !== "ready" ? labels[condition]
        : muted ? labels.muted : action === "select" && attached ? labels.selected : labels[action];
    const color = muted ? rgb.pink : condition === "locked" || boost ? rgb.amber : available ? rgb.mint : rgb.quiet;

    let icon: Icon = "channel";
    let control: string = labels[action];
    if (action === "select") icon = channelIcon(settings.icon, name, alias);
    else if (action === "volume") {
        icon = settings.mode === "set" ? "fader" : settings.mode === "down" ? "minus" : "plus";
        control = settings.mode === "set" ? formatDb(keyVolumeAmount(settings)) : `${keyVolumeAmount(settings)} dB`;
    } else if (action === "mute") {
        icon = muted ? "silence" : "speaker";
        control = muted ? labels.muted : labels.mute;
    } else if (action === "window") {
        icon = "fader";
        control = labels[settings.mode === "hide" ? "hide" : "window"];
    } else if (action === "meter") icon = "meter";
    else if (action === "gate") {
        icon = target?.enabled ? "speaker" : "silence";
        control = !available || target?.enabled == null ? labels.gate : target.enabled ? labels.on : labels.off;
    }

    let detail = "";
    if (available && settings.showDb !== false && action !== "window" && !(compact && action !== "select")) {
        if (action === "meter") detail = target?.peak == null ? labels.noSignal : formatDb(target.peak) + "FS";
        else if (action === "gate") detail = target?.enabled == null ? labels.noSignal : target.enabled ? labels.on : labels.off;
        else detail = target?.off ? labels.off : target?.db == null ? labels.noSignal : formatDb(target.db);
    }
    const measured = available && settings.meter !== false && (dial || !compact || action === "meter");
    return {
        ...caption, action, detail, status, control, color, state: condition, icon, compact, selected: attached, muted, muteLabel: muted ? labels.muted : "", boost,
        level: measured ? meter(target?.peak) : null,
        meters: measured && action === "meter" ? meterLevels(target) : undefined,
    };
}

export function dialFeedback(face: Face): DialFeedback {
    return {
        title: fitCaption(face, 135, 16, 20),
        value: [face.detail, face.state === "ready" && !face.muted ? "" : face.status].filter(Boolean).join(" · "),
        indicator: face.level ?? 0,
        icon: "imgs/volume.png",
    };
}

function xml(value: string): string {
    return value.replace(/[&<>"']/g, char => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&apos;" })[char]!);
}

function fit(value: string, width: number, size: number, limit = 32): string {
    const clean = value.replace(/[\x00-\x1f\x7f]/g, " ");
    const chars = Array.from(clean);
    const widthOf = (char: string) => size * (/^[iIl1| .,:’']$/.test(char) ? 0.36
        : /^[MW@%&]$/.test(char) ? 0.92 : /^[\x20-\x7e]$/.test(char) ? 0.62 : 1);
    let used = 0;
    for (let i = 0; i < chars.length; i++) {
        used += widthOf(chars[i]!);
        if (used > width || i >= limit) {
            let end = i;
            let occupied = used - widthOf(chars[i]!);
            while (end > 0 && occupied + size * 0.8 > width) occupied -= widthOf(chars[--end]!);
            return chars.slice(0, end).join("") + "…";
        }
    }
    return clean;
}

function fitCaption({ title, side }: Caption, width: number, size: number, limit?: number): string {
    return side ? fit(title, width - size * 1.75, size, limit) + ` · ${side}` : fit(title, width, size, limit);
}

function text(value: string, x: number, y: number, size: number, color: string, align = "middle", weight = 700): string {
    return value ? `<text x="${x}" y="${y}" text-anchor="${align}" font-size="${size}" font-weight="${weight}" fill="${color}">${xml(value)}</text>` : "";
}

function segments(value: Level, x: number, y: number, width: number, height: number, count: number, gap: number, lane: string): string {
    const step = (width + gap) / count;
    const filled = Math.floor((value ?? 0) / 100 * count);
    const ticks = Array.from({ length: count }, (_, i) => {
        const active = i < filled;
        const percent = (i + 1) / count;
        const color = !active ? rgb.track : percent > 0.9 ? rgb.pink : percent > 0.68 ? rgb.meterYellow : rgb.meterGreen;
        return `<rect x="${(x + i * step).toFixed(2)}" y="${y}" width="${(step - gap).toFixed(2)}" height="${height}" rx="1" fill="${color}"/>`;
    }).join("");
    return `<g data-lane="${lane}" data-lit="${filled}">${ticks}</g>`;
}

const svgStart = 'xmlns="http://www.w3.org/2000/svg" font-family="Segoe UI, Malgun Gothic, sans-serif"';
function svgImage(svg: string): string {
    return "data:image/svg+xml;base64," + Buffer.from(svg, "utf8").toString("base64");
}

const keyCache = new Map<string, string>();
function cachedImage(cache: Map<string, string>, key: string, render: () => string): string {
    const hit = cache.get(key);
    if (hit) return hit;
    const value = svgImage(render());
    if (cache.size >= 256) cache.delete(cache.keys().next().value!);
    cache.set(key, value);
    return value;
}

export function keyImage(face: Face): string {
    return cachedImage(keyCache, JSON.stringify(face), () => {
        const chosen = face.action === "select" && face.selected;
        const red = face.muted && (chosen || face.action === "mute");
        const mint = chosen && !red;
        const fg = mint ? rgb.ink : rgb.white;
        const solid = red || mint;
        const bg = red ? rgb.red : mint ? rgb.mint : rgb.background;
        const icon = solid ? fg : face.muted ? rgb.pink
            : face.state === "ready" || face.state === "choose" ? rgb.white : face.color;
        const accent = solid ? fg : face.color;
        const label = fitCaption(face, 74, 12);
        let content = "";
        if (face.action === "select") {
            const footer = face.muted ? face.status : face.state === "ready" ? face.detail : face.status;
            const size = face.state === "ready" ? 13 : 12;
            content = text(fitCaption(face, 76, 14), 42, 17, 14, fg) + drawIcon(face.icon, 34, 24, icon)
                + text(fit(footer, 76, size), 42, 74, size, face.boost ? (mint ? rgb.amberInk : rgb.amber) : accent);
            if (!face.compact && face.level !== null)
                content += segments(face.level, 12, 79, 60, 2, 12, 1, "mono");
        } else if (face.action === "meter") {
            content = text(label, 42, 16, 12, fg);
            const level = face.meters;
            if (level && "left" in level) {
                content += text("L", 10, 39, 8, rgb.quiet) + segments(level.left, 17, 31, 60, 8, 10, 1.3, "L")
                    + text("R", 10, 55, 8, rgb.quiet) + segments(level.right, 17, 47, 60, 8, 10, 1.3, "R");
            } else if (level) content += segments(level.mono, 8, 36, 68, 10, 12, 1.4, "mono");
            else content += drawIcon("meter", 25, 27, rgb.quiet);
            const footer = face.state !== "ready" || face.muted ? face.status : face.detail || face.control;
            content += text(fit(footer, 76, 11), 42, 73, 11, accent);
        } else if (face.compact) {
            const usable = face.state === "ready" || face.state === "choose";
            const status = usable ? face.control : face.status;
            const size = usable ? 14 : 12;
            content = drawIcon(face.icon, 36, 13, icon) + text(fit(status, 76, size), 42, 70, size, usable ? fg : accent);
        } else {
            const usable = face.state === "ready" || face.state === "choose";
            const direction = face.icon === "minus" ? "−" : face.icon === "plus" ? "+" : "";
            const status = usable ? direction + face.control : face.status;
            const muteStatus = face.action === "volume" ? face.muteLabel : "";
            const detail = face.state === "choose" ? face.status : face.detail;
            const size = usable ? 14 : 12;
            const footer = muteStatus && detail
                ? text(fit(muteStatus, 34, 10), 6, 75, 10, rgb.pink, "start")
                    + text(fit(detail, 37, 9), 78, 75, 9, fg, "end", 600)
                : text(fit(muteStatus || detail, 76, 11), 42, 75, 11, muteStatus ? rgb.pink : fg, "middle", 600);
            content = text(label, 42, 15, 12, fg) + drawIcon(face.icon, 27, 20, icon)
                + text(fit(status, 76, size), 42, footer ? 61 : 69, size, muteStatus && usable ? fg : accent)
                + footer;
            if (face.level !== null) content += segments(face.level, 12, 79, 60, 2, 12, 1, "mono");
        }
        const outline = chosen && red ? `<rect x="1" y="1" width="82" height="82" rx="8" fill="none" stroke="${rgb.mint}" stroke-width="2"/>` : "";
        return `<svg ${svgStart} width="144" height="144" viewBox="0 0 84 84"><rect width="84" height="84" rx="8" fill="${bg}"/>${content}${outline}</svg>`;
    });
}

const infobarCache = new Map<string, string>();
export function infobarFeedback(id: string | undefined, settings: Settings, state: MixerState | null,
    language: DeckLanguage, alias?: string): InfobarFeedback {
    const labels = messages[language];
    const targets = state?.targets ?? [];
    const target = targets.find(row => row.id === id);
    const condition = displayState("infobar", id, state, target);
    const meterTarget = condition === "ready" || condition === "locked" ? target : undefined;
    const caption = captionFor(settings.showName === false ? labels.infobar : targetName(id, language, targets),
        id, settings.showName === false ? undefined : alias);
    const kind = id?.split(":")[0];
    const path = kind === "virtual" ? labels.playback : kind === "loopback" || kind === "hwloop" ? labels.loopback
        : kind === "send" ? labels.send : kind === "stream" ? labels.stream : kind === "bus" ? labels.bus
        : kind === "output" ? labels.output : kind === "input" ? labels.input : "";
    const center = !meterTarget ? "" : condition === "locked" ? labels.locked : path;
    const status = !meterTarget ? (condition === "choose" ? "" : labels[condition])
        : meterTarget.muted ? labels.muted : settings.showDb === false ? ""
        : meterTarget.off ? labels.off : meterTarget.db == null ? labels.noSignal : formatDb(meterTarget.db);
    const color = !meterTarget ? rgb.quiet : meterTarget.muted ? rgb.pink : (meterTarget.db ?? 0) > 0 ? rgb.amber : rgb.mint;
    const level = settings.meter === false ? undefined : meterLevels(meterTarget);
    const key = JSON.stringify({ caption, center, status, color, level });
    const canvas = cachedImage(infobarCache, key, () => {
        const top = text(fitCaption(caption, 91, 13), 6, 16, 13, rgb.white, "start")
            + text(fit(center, 72, 10), 137, 16, 10, rgb.quiet, "middle", 600)
            + text(fit(status, center ? 50 : 110, 12), 226, 16, 12, color, "end");
        const bars = level && "mono" in level
            ? text(labels.level, 6, 38, 8, rgb.quiet, "start") + segments(level.mono, 34, 30, 192, 9, 18, 2, "mono")
            : text("L", 6, 32, 9, rgb.quiet, "start") + segments(level?.left ?? null, 18, 24, 208, 8, 18, 2, "L")
                + text("R", 6, 45, 9, rgb.quiet, "start") + segments(level?.right ?? null, 18, 37, 208, 8, 18, 2, "R");
        return `<svg ${svgStart} width="232" height="50" viewBox="0 0 232 50"><rect width="232" height="50" fill="${rgb.background}"/>${top}${bars}</svg>`;
    });
    return { canvas };
}
