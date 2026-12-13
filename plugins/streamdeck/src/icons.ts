import { channelIcons } from "./protocol.ts";
import type { ChannelIcon, Settings } from "./protocol.ts";

const paths = {
    mic: '<rect x="11" y="3" width="10" height="17" rx="5"/><path d="M6.5 14v1a9.5 9.5 0 0 0 19 0v-1M16 24.5V29M11 29H21"/>',
    chat: '<path d="M4 17v-2a12 12 0 0 1 24 0v6a6 6 0 0 1-6 6h-4"/><rect x="4" y="13" width="6" height="11" rx="2.5"/><rect x="22" y="13" width="6" height="10" rx="2.5"/><rect x="13.5" y="25.3" width="5.5" height="3.4" rx="1.7" fill="currentColor" stroke="none"/>',
    game: '<path d="M10 7a6 6 0 0 0-6 5L1.8 22a3.6 3.6 0 0 0 6.3 3l3.6-4h8.6l3.6 4a3.6 3.6 0 0 0 6.3-3L28 12a6 6 0 0 0-6-5Z"/><path d="M7 14h6M10 11v6"/><circle cx="20.5" cy="15.5" r="1.35" stroke="none" fill="currentColor"/><circle cx="24.5" cy="12.5" r="1.35" stroke="none" fill="currentColor"/>',
    music: '<path d="M11 24V7l16-3v17M11 12l16-3"/><ellipse cx="7.1" cy="25" rx="4" ry="3.4"/><ellipse cx="23" cy="22" rx="4" ry="3.4"/>',
    browser: '<circle cx="16" cy="16" r="12"/><path d="M4 16h24M16 4c-7 7-7 17 0 24 7-7 7-17 0-24Z"/>',
    system: '<rect x="3" y="5" width="26" height="18" rx="3"/><path d="M16 23v5M10 28h12"/>',
    speaker: '<path d="M4 12h6l7-6v20l-7-6H4Z M21 11a7 7 0 0 1 0 10 M25 7a12 12 0 0 1 0 18"/>',
    silence: '<path d="M3 12h6l7-6v20l-7-6H3Z M21 12l8 8 M29 12l-8 8"/>',
    broadcast: '<circle cx="16" cy="12" r="2"/><path d="M9 5a10 10 0 0 0 0 14M23 5a10 10 0 0 1 0 14M5 2a14 14 0 0 0 0 20M27 2a14 14 0 0 1 0 20M10 29l6-14 6 14m-10-5h8"/>',
    dac: '<rect x="3" y="6" width="26" height="20" rx="4"/><circle cx="21" cy="16" r="4"/><path d="M7 13h4m-4 6h4"/>',
    channel: '<path d="M2 16h5l3-7 4 15 4-19 4 15 3-4h5"/>',
    plus: '<path stroke-width="3" d="M4 16h24M16 4v24"/>',
    minus: '<path stroke-width="3" d="M4 16h24"/>',
    fader: '<path d="M6 4v6m0 6v12M16 4v13m0 6v5M26 4v3m0 6v15"/><rect x="2.5" y="10" width="7" height="6" rx="2"/><rect x="12.5" y="17" width="7" height="6" rx="2"/><rect x="22.5" y="7" width="7" height="6" rx="2"/>',
    meter: '<path d="M4 26V16m6 10V10m6 16V5m6 21V12m6 14V8"/>',
} as const satisfies Record<ChannelIcon | "silence" | "plus" | "minus" | "fader" | "meter", string>;

export type Icon = keyof typeof paths;

const matches: readonly (readonly [ChannelIcon, RegExp])[] = [
    ["mic", /\b(?:mic(?:rophone)?|vocals?)\b|마이크/i],
    ["chat", /\b(?:discord|chat|voice|teams|zoom|slack)\b|디스코드|음성|채팅/i],
    ["game", /\b(?:game|gaming|steam)\b|게임/i],
    ["music", /\b(?:music|spotify|itunes|song)\b|음악/i],
    ["browser", /\b(?:browser|chrome|firefox|edge|vivaldi|opera)\b|브라우저/i],
    ["system", /\b(?:system|windows|desktop)\b|시스템/i],
    ["broadcast", /\b(?:obs|stream(?:ing)?|broadcast)\b|방송|스트림/i],
    ["dac", /\b(?:dac|spdif|s\/pdif|optical)\b|광출력/i],
    ["speaker", /\b(?:speaker|headphones|monitors?)\b|스피커|헤드폰/i],
];

export function channelIcon(requested: Settings["icon"], name: string, alias?: string): ChannelIcon {
    if (requested && requested !== "auto" && channelIcons.includes(requested)) return requested;
    for (const text of [alias, name]) {
        const icon = text && matches.find(([, expression]) => expression.test(text))?.[0];
        if (icon) return icon;
    }
    return "channel";
}

export function drawIcon(icon: Icon, size: number, y: number, color: string): string {
    return `<g data-icon="${icon}" transform="translate(${(84 - size) / 2} ${y}) scale(${size / 32})" style="color:${color}" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" fill="none">${paths[icon]}</g>`;
}
