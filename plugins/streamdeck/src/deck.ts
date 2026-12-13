import { integerSetting as number, isTargetId, keyVolumeAmount, localAlias, supportsAction } from "./protocol.ts";
import type { ActionName, DeckTarget, MixerState, Request, Settings } from "./protocol.ts";
import type { MixerConnection } from "./pipe.ts";
import { dialFeedback, faceFor, hardwareTarget, infobarFeedback, keyImage } from "./render.ts";
import type { DeckLanguage, DialFeedback, InfobarFeedback } from "./render.ts";

export type ActionRef = {
    id: string;
    device: string;
    kind: ActionName;
    dial: boolean;
    neo?: boolean;
    alert(): void;
};
export type View = ActionRef & {
    image(image: string): void;
    feedback(value: DialFeedback): void;
    infobar?(value: InfobarFeedback): void;
};
export type TargetList = { event: "targets"; online: boolean; locked: boolean; targets: DeckTarget[] };

type Visible = { view: View; settings: Settings; painted?: string };
type Repeater = { timer?: NodeJS.Timeout; expires: number; request: Request };
type PressedDial = { target?: string; turned: boolean; cancelled: boolean };
type Selection = { target: string; source: string; neo?: boolean; automatic?: boolean };
type PageTransition = {
    selection: Selection;
    counterpart: string;
    outgoing: Map<string, string>;
    retiredHeld: Set<string>;
    infobarOnly: boolean;
    deadline: number;
    quietUntil: number;
    timer?: NodeJS.Timeout;
};
const PAGE_QUIET_MS = 120;
const PAGE_WAIT_MS = 1000;

function pageCounterpart(target: string): string | undefined {
    if (!isTargetId(target)) return;
    const [kind, slot] = target.split(":");
    if (kind === "virtual") return `send:${slot}`;
    if (kind === "send") return `virtual:${slot}`;
}

export class DeckController {
    private readonly visible = new Map<string, Visible>();
    private readonly selected = new Map<string, Selection>();
    private readonly pageTransitions = new Map<string, PageTransition>();
    private readonly heldKeys = new Set<string>();
    private readonly repeaters = new Map<string, Repeater>();
    private readonly dials = new Map<string, PressedDial>();
    private readonly unsubscribe: () => void;
    private renderTimer: NodeJS.Timeout | undefined;
    private inspector: string | undefined;
    private inspectorSignature = "";

    private readonly mixer: MixerConnection;
    private readonly language: DeckLanguage;
    private readonly sendToInspector: (context: string, payload: TargetList) => void;
    private readonly delay: number;
    private readonly repeatRate: number;
    private readonly holdLimit: number;

    constructor(
        mixer: MixerConnection, language: DeckLanguage, sendToInspector: (context: string, payload: TargetList) => void,
        delay = 375, repeatRate = 125, holdLimit = 8000,
    ) {
        this.mixer = mixer;
        this.language = language;
        this.sendToInspector = sendToInspector;
        this.delay = delay;
        this.repeatRate = repeatRate;
        this.holdLimit = holdLimit;
        this.unsubscribe = mixer.subscribe(() => this.stateChanged());
    }

    stop(): void {
        this.unsubscribe();
        clearTimeout(this.renderTimer);
        for (const id of this.repeaters.keys()) this.stopRepeat(id);
        this.dials.clear();
        this.heldKeys.clear();
        this.visible.clear();
        this.selected.clear();
        for (const device of this.pageTransitions.keys()) this.clearPageTransition(device);
    }

    appear(view: View, settings: Settings): void {
        const pageChanged = this.notePageLifecycle(view, settings, true);
        this.removeView(view.id, pageChanged);
        const entry = { view, settings };
        this.visible.set(view.id, entry);
        if (view.kind === "select") this.clearAmbiguousAutoSelection(view.device);
        if (pageChanged || view.kind === "infobar" || view.kind === "select") this.repaintDevice(view.device);
        else this.paint(entry);
    }

    disappear(id: string): void {
        const entry = this.visible.get(id);
        const pageChanged = entry ? this.notePageLifecycle(entry.view, entry.settings, false) : false;
        this.removeView(id, pageChanged);
        if (entry && (pageChanged || entry.view.kind === "infobar" || entry.view.kind === "select"))
            this.repaintDevice(entry.view.device);
    }

    private removeView(id: string, keepHeld = false): void {
        const entry = this.visible.get(id);
        const transition = entry && keepHeld ? this.pageTransitions.get(entry.view.device) : undefined;
        if (transition && this.heldKeys.has(id)) transition.retiredHeld.add(id);
        else if (!keepHeld) this.heldKeys.delete(id);
        this.visible.delete(id);
        this.stopRepeat(id);
        this.dials.delete(id);
    }

    forgetDevice(device: string): void {
        this.selected.delete(device);
        this.clearPageTransition(device);
        for (const [id, entry] of this.visible)
            if (entry.view.device === device) this.removeView(id);
    }

    private repaintDevice(device: string): void {
        for (const entry of this.visible.values())
            if (entry.view.device === device) this.paint(entry);
    }

    settings(id: string, settings: Settings): void {
        const entry = this.visible.get(id);
        if (!entry) return;
        this.stopRepeat(id);
        this.cancelDial(id);
        entry.settings = settings;
        const { view } = entry;
        if (view.kind === "select") this.clearAmbiguousAutoSelection(view.device);
        if (view.kind === "infobar" || view.kind === "select") this.repaintDevice(view.device);
        else this.paint(entry);
    }

    keyDown(action: ActionRef, settings: Settings, multi = false, desiredState?: number): void {
        if (action.kind === "meter" || action.kind === "infobar") return;
        // An action that left the display can no longer write to the current selection.
        if (!multi && action.neo && this.sharedAudioControl(action, settings) && !this.visible.has(action.id)) return;
        if (!multi) {
            if (this.heldKeys.has(action.id)) return;
            this.heldKeys.add(action.id);
        }
        if (this.pageTransitions.has(action.device) &&
            (action.kind === "select" || this.sharedAudioControl(action, settings))) {
            action.alert();
            return;
        }
        if (action.kind === "select") {
            const state = this.mixer.state;
            if (!action.device || !isTargetId(settings.target) || !state?.online ||
                !state.targets.some(target => target.id === settings.target && target.available)) {
                action.alert();
                return;
            }
            const previous = this.selected.get(action.device);
            if (previous?.target === settings.target && previous.source === action.id && !previous.automatic) return;
            this.selected.set(action.device, {
                target: settings.target, source: action.id, neo: this.visible.get(action.id)?.view.neo,
            });
            for (const entry of this.visible.values()) {
                if (entry.view.device !== action.device) continue;
                if (previous?.target !== settings.target && this.followsSelection(entry.settings)) {
                    this.stopRepeat(entry.view.id);
                    this.cancelDial(entry.view.id);
                }
                this.paint(entry);
            }
            return;
        }

        const target = this.resolve(action, settings);
        const input = this.keyRequest(action.kind, settings, target, multi ? desiredState : undefined);
        const request = input && this.prepare(input);
        if (!request) {
            action.alert();
            return;
        }
        const first = this.send(action, request);

        if (!multi && action.kind === "volume" && settings.repeat === true && request.op === "adjust" &&
            this.visible.has(action.id)) {
            this.startRepeat(action, request, first);
        }
    }

    keyUp(id: string): void {
        this.heldKeys.delete(id);
        this.stopRepeat(id);
    }

    dialDown(action: ActionRef, settings: Settings): void {
        const target = this.resolve(action, settings);
        if (!this.dials.has(action.id))
            this.dials.set(action.id, { target, turned: false, cancelled: !this.allowed({ op: "adjust", target }) });
    }

    dialRotate(action: ActionRef, settings: Settings, ticks: number, pressed: boolean): void {
        if (!Number.isSafeInteger(ticks) || ticks === 0) return;
        const gesture = this.dials.get(action.id);
        if (gesture) gesture.turned = true;
        const target = this.resolve(action, settings);
        if (gesture && (gesture.cancelled || gesture.target !== target)) {
            action.alert();
            return;
        }
        const step = pressed ? number(settings.pressedStep, 5, 1, 24) : number(settings.step, 1, 1, 24);
        this.issue(action, { op: "adjust", target, value: number(ticks, 0, -100, 100) * step });
    }

    dialUp(action: ActionRef, settings: Settings): void {
        const gesture = this.dials.get(action.id);
        this.dials.delete(action.id);
        if (!gesture || gesture.turned) return;
        const target = this.resolve(action, settings);
        if (gesture.cancelled || gesture.target !== target) {
            action.alert();
            return;
        }
        this.issue(action, { op: "toggleMute", target });
    }

    touch(action: ActionRef, settings: Settings, held: boolean): void {
        if (held) return;
        const gesture = this.dials.get(action.id);
        if (gesture) gesture.turned = true;
        this.issue(action, { op: "set", target: this.resolve(action, settings), value: number(settings.resetDb, 0, -120, 24) });
    }

    inspectorOpened(context: string): void {
        this.inspector = context;
        this.publishTargets(true);
    }

    inspectorClosed(context: string): void {
        if (this.inspector === context) {
            this.inspector = undefined;
            this.inspectorSignature = "";
        }
    }

    // A layout request is asynchronous. Block shared inputs before waiting for a new Infobar to register.
    infobarAppearing(device: string): void {
        if (this.pageTransitions.has(device) || [...this.visible.values()].some(({ view }) =>
            view.device === device && view.kind === "infobar")) {
            if (this.notePageChange(device, true)) this.repaintDevice(device);
        }
    }

    private sharedAudioControl(action: ActionRef, settings: Settings): boolean {
        return this.followsSelection(settings) && (action.kind === "volume" || action.kind === "mute" || action.kind === "gate");
    }

    private notePageLifecycle(view: View, settings: Settings, appearing: boolean): boolean {
        if (!view.neo) return false;
        const selection = this.selected.get(view.device);
        if (!selection?.neo) return false;
        const counterpart = pageCounterpart(selection.target);
        if (!counterpart) return false;
        if (view.kind !== "select" && view.kind !== "infobar" && !this.sharedAudioControl(view, settings)) return false;
        if (!this.pageTransitions.has(view.device)) {
            // A finished layout request can arrive after selection has already settled.
            if (view.kind === "infobar" && (appearing || [...this.visible.values()].some(entry =>
                entry.view.device === view.device && entry.view.kind === "infobar" && entry.view.id !== view.id))) return false;
            // An incoming bank can appear before any outgoing action disappears.
            if (appearing && view.kind === "select" && settings.target?.split(":")[0] === selection.target.split(":")[0])
                return false;
            // Losing an alternate label alone does not move an existing exact selection.
            if (!appearing && view.kind === "select" && view.id !== selection.source && settings.target === selection.target &&
                [...this.visible.values()].some(entry => entry.view.device === view.device && entry.view.kind === "select" &&
                    entry.view.id !== view.id && entry.settings.target === selection.target)) return false;
        }
        return this.notePageChange(view.device, view.kind === "infobar");
    }

    private notePageChange(device: string, infobarOnly: boolean): boolean {
        const selection = this.selected.get(device);
        const counterpart = selection?.neo ? pageCounterpart(selection.target) : undefined;
        if (!selection || !counterpart) return false;
        let transition = this.pageTransitions.get(device);
        const now = Date.now();
        if (!transition) {
            const bank = selection.target.split(":")[0] + ":";
            const outgoing = new Map<string, string>();
            for (const { view, settings } of this.visible.values()) {
                if (view.device !== device || view.kind !== "select" || !settings.target?.startsWith(bank)) continue;
                // A same-target key may already have appeared on the destination page.
                if (settings.target === selection.target && view.id !== selection.source) continue;
                outgoing.set(view.id, settings.target);
            }
            if (!outgoing.size) return false;
            transition = {
                selection, counterpart, outgoing, retiredHeld: new Set(), infobarOnly,
                deadline: now + PAGE_WAIT_MS, quietUntil: now,
            };
            this.pageTransitions.set(device, transition);
            this.cancelSharedGestures(device);
        } else if (!infobarOnly) transition.infobarOnly = false;
        transition.quietUntil = now + PAGE_QUIET_MS;
        this.schedulePageSettlement(device, transition, Math.min(PAGE_QUIET_MS, transition.deadline - now));
        return true;
    }

    private schedulePageSettlement(device: string, transition: PageTransition, delay: number): void {
        clearTimeout(transition.timer);
        transition.timer = setTimeout(() => this.settlePage(device, transition), Math.max(0, delay)).unref();
    }

    private settlePage(device: string, transition: PageTransition): void {
        if (this.pageTransitions.get(device) !== transition) return;
        const now = Date.now();
        if (now < transition.quietUntil && now < transition.deadline) {
            this.schedulePageSettlement(device, transition, Math.min(transition.quietUntil, transition.deadline) - now);
            return;
        }
        const outgoingVisible = [...transition.outgoing].some(([id, target]) => this.visible.get(id)?.settings.target === target);
        const incomingBank = transition.counterpart.split(":")[0] + ":";
        const selectors = [...this.visible.values()].filter(({ view }) => view.device === device && view.kind === "select");
        const incomingCount = selectors.filter(({ settings }) => settings.target?.startsWith(incomingBank)).length;
        const matching = selectors.filter(({ settings }) => settings.target === transition.counterpart);
        const exact = selectors.filter(({ settings }) => settings.target === transition.selection.target);
        const candidate = matching.length ? matching[0] : exact[0];
        const target = candidate?.settings.target;
        const unique = matching.length ? matching.length === 1 && !exact.length : exact.length === 1;
        const ready = !transition.infobarOnly && !outgoingVisible && now >= transition.quietUntil && unique;
        // A partial incoming bank may stay incomplete for a while. Keep it guarded while selectors arrive.
        if (ready && candidate && target && this.targetAvailable(target) &&
            (incomingCount >= transition.outgoing.size || !matching.length || now >= transition.deadline)) {
            this.selected.set(device, { target, source: candidate.view.id, neo: true, automatic: true });
        } else if (now < transition.deadline) {
            this.schedulePageSettlement(device, transition, transition.deadline - now);
            return;
        } else {
            // Infobar callbacks can lead a real navigation. Only keep the exact, still-visible selection
            // after the full observation window has passed without any selector or shared-key lifecycle event.
            const original = exact.some(({ view }) => view.id === transition.selection.source);
            if (!transition.infobarOnly || !original || !this.targetAvailable(transition.selection.target))
                this.selected.delete(device);
        }
        this.clearPageTransition(device);
        this.clearAmbiguousAutoSelection(device);
        this.repaintDevice(device);
    }

    private clearAmbiguousAutoSelection(device: string): void {
        const selection = this.selected.get(device);
        if (!selection?.automatic || this.pageTransitions.has(device)) return;
        const matches = [...this.visible.values()].filter(({ view, settings }) =>
            view.device === device && view.kind === "select" && settings.target === selection.target);
        if (matches.length < 2) return;
        this.selected.delete(device);
        this.cancelSharedGestures(device);
    }

    private cancelSharedGestures(device: string): void {
        for (const { view, settings } of this.visible.values()) {
            if (view.device !== device || !this.sharedAudioControl(view, settings)) continue;
            this.stopRepeat(view.id);
            this.cancelDial(view.id);
        }
    }

    private targetAvailable(target: string | undefined): boolean {
        const state = this.mixer.state;
        return state?.online === true && state.targets.some(row => row.id === target && row.available);
    }

    private clearPageTransition(device: string): void {
        const transition = this.pageTransitions.get(device);
        if (!transition) return;
        clearTimeout(transition.timer);
        for (const id of transition.retiredHeld) {
            if (!this.visible.has(id)) this.heldKeys.delete(id);
        }
        this.pageTransitions.delete(device);
    }

    private followsSelection(settings: Settings): boolean {
        return settings.target === undefined || settings.target === "selected";
    }

    private resolve(action: ActionRef, settings: Settings): string | undefined {
        if (this.followsSelection(settings))
            return this.pageTransitions.has(action.device) ? undefined : this.selected.get(action.device)?.target;
        return isTargetId(settings.target) ? settings.target : undefined;
    }

    private keyRequest(kind: ActionName, settings: Settings, target: string | undefined, desiredState?: number): Request | undefined {
        if (kind === "window") {
            if (settings.mode === "hide") return { op: "hide" };
            if (settings.mode === "show" || settings.mode === undefined) return { op: "show" };
            return;
        }
        if (!target) return;
        if (kind === "volume") {
            if (settings.mode === "set") return { op: "set", target, value: keyVolumeAmount(settings) };
            if (settings.mode === "down" || settings.mode === "up" || settings.mode === undefined)
                return { op: "adjust", target, value: keyVolumeAmount(settings) * (settings.mode === "down" ? -1 : 1) };
            return;
        }
        if (kind !== "mute" && kind !== "gate") return;
        if (desiredState !== undefined)
            return desiredState === 0 || desiredState === 1 ? { op: kind, target, value: desiredState === 1 } : undefined;
        const mode = settings.mode ?? "toggle";
        if (mode === "on" || mode === "off") return { op: kind, target, value: mode === "on" };
        if (mode === "toggle") return { op: kind === "mute" ? "toggleMute" : "toggleGate", target };
    }

    private allowed(request: Request): boolean {
        const state = this.mixer.state;
        if (!state) return false;
        if (request.op === "show" || request.op === "hide") return true;
        const target = state.targets.find(row => row.id === request.target);
        if (!state.online || !target?.available || !target.writable ||
            (state.locked && hardwareTarget(target.id))) return false;
        if (request.op === "gate" || request.op === "toggleGate") return supportsAction("gate", target);
        if (request.op === "mute" || request.op === "toggleMute") return supportsAction("mute", target);
        return supportsAction("volume", target);
    }

    private prepare(request: Request): Request | undefined {
        if (!this.allowed(request)) return;
        const target = this.mixer.state?.targets.find(row => row.id === request.target);
        if (request.op === "set" && target?.minDb != null && target.maxDb != null) {
            const lo = Math.ceil(target.minDb);
            const hi = Math.floor(target.maxDb);
            request = { ...request, value: number(request.value, 0, lo, hi) };
        } else if (request.op === "adjust" && target?.minDb != null && target.maxDb != null) {
            const span = Math.min(120, Math.max(1, Math.ceil(target.maxDb - target.minDb)));
            request = { ...request, value: number(request.value, 0, -span, span) };
        }
        return request;
    }

    private issue(action: ActionRef, input: Request): void {
        const request = this.prepare(input);
        if (request) void this.send(action, request);
        else action.alert();
    }

    private async send(action: ActionRef, request: Request): Promise<boolean> {
        try {
            if ((await this.mixer.request(request)).ok) return true;
        } catch {
            // Surface a transport failure the same way as a rejected command.
        }
        action.alert();
        return false;
    }

    private startRepeat(action: ActionRef, request: Request, first: Promise<boolean>): void {
        this.stopRepeat(action.id);
        const loop: Repeater = { expires: Date.now() + this.holdLimit, request };
        this.repeaters.set(action.id, loop);

        const next = async (): Promise<void> => {
            const entry = this.visible.get(action.id);
            if (this.repeaters.get(action.id) !== loop || !entry) return;
            const input = this.prepare(request);
            if (Date.now() >= loop.expires || this.resolve(action, entry.settings) !== request.target || !input) {
                this.stopRepeat(action.id);
                return;
            }
            const ok = await this.send(action, input);
            if (this.repeaters.get(action.id) !== loop) return;
            if (!ok) { this.stopRepeat(action.id); return; }
            loop.timer = setTimeout(() => void next(), this.repeatRate).unref();
        };
        void first.then(ok => {
            if (this.repeaters.get(action.id) !== loop) return;
            if (!ok) { this.stopRepeat(action.id); return; }
            loop.timer = setTimeout(() => void next(), this.delay).unref();
        });
    }

    private stopRepeat(id: string): void {
        clearTimeout(this.repeaters.get(id)?.timer);
        this.repeaters.delete(id);
    }

    private cancelDial(id: string): void {
        const gesture = this.dials.get(id);
        if (gesture) gesture.cancelled = true;
    }

    private stateChanged(): void {
        for (const [id, loop] of this.repeaters)
            if (!this.allowed(loop.request)) this.stopRepeat(id);
        for (const gesture of this.dials.values())
            if (!this.allowed({ op: "adjust", target: gesture.target })) gesture.cancelled = true;
        this.publishTargets();
        if (!this.renderTimer) {
            this.renderTimer = setTimeout(() => {
                this.renderTimer = undefined;
                for (const entry of this.visible.values()) this.paint(entry);
            }, 100).unref();
        }
    }

    private publishTargets(force = false): void {
        if (!this.inspector) return;
        const state = this.mixer.state;
        const targets = state?.targets ?? [];
        const payload: TargetList = {
            event: "targets", online: state?.online ?? false, locked: state?.locked ?? true, targets,
        };
        const signature = JSON.stringify({ ...payload, targets: targets.map(({ peak: _peak, peakL: _left, peakR: _right, ...target }) => target) });
        if (force || this.inspectorSignature !== signature) {
            this.inspectorSignature = signature;
            this.sendToInspector(this.inspector, payload);
        }
    }

    private visibleAlias(device: string, selection: Selection | undefined): string | undefined {
        if (!selection) return;
        const aliases = new Set<string | undefined>();
        for (const { view, settings } of this.visible.values()) {
            if (view.device !== device || view.kind !== "select" || settings.target !== selection.target) continue;
            const alias = localAlias(settings.alias);
            if (view.id === selection.source) return alias;
            aliases.add(alias);
        }
        if (aliases.size === 1) return aliases.values().next().value;
    }

    private autoCompact(view: View, target: string | undefined): boolean {
        if (!view.neo) return false;
        // A compact control hides its target name. The Infobar must already show that same target.
        const hidesName = view.kind === "volume" || view.kind === "mute" || view.kind === "gate";
        for (const { view: other, settings } of this.visible.values()) {
            if (other.device !== view.device || other.kind !== "infobar") continue;
            if (!hidesName || (target && settings.showName !== false && this.resolve(other, settings) === target)) return true;
        }
        return false;
    }

    private paint(entry: Visible): void {
        const { view, settings } = entry;
        const target = this.resolve(view, settings);
        const selection = this.selected.get(view.device);
        if (view.kind === "infobar") {
            const alias = target && this.followsSelection(settings) ? this.visibleAlias(view.device, selection) : undefined;
            const feedback = infobarFeedback(target, settings, this.mixer.state, this.language, alias);
            if (entry.painted !== feedback.canvas) {
                entry.painted = feedback.canvas;
                view.infobar?.(feedback);
            }
            return;
        }
        const selected = !this.pageTransitions.has(view.device) && target !== undefined && target === selection?.target;
        const compact = this.autoCompact(view, target);
        const face = faceFor(view.kind, settings, target, selected, this.mixer.state, this.language, view.dial, { compact });
        if (view.dial) {
            const feedback = dialFeedback(face);
            const signature = JSON.stringify(feedback);
            if (entry.painted !== signature) {
                entry.painted = signature;
                view.feedback(feedback);
            }
        } else {
            const image = keyImage(face);
            if (entry.painted !== image) {
                entry.painted = image;
                view.image(image);
            }
        }
    }
}
