import { DeviceType, SingletonAction } from "@elgato/streamdeck";
import type {
    DialAction, DialDownEvent, DialRotateEvent, DialUpEvent, DidReceiveSettingsEvent, KeyAction, KeyDownEvent, KeyUpEvent,
    NeoInfobarAction, PropertyInspectorDidAppearEvent, PropertyInspectorDidDisappearEvent, SendToPluginEvent, TouchTapEvent,
    WillAppearEvent, WillDisappearEvent, streamDeck,
} from "@elgato/streamdeck";
import { actionNames, record } from "./protocol.ts";
import type { ActionName, Settings } from "./protocol.ts";
import type { DeckController } from "./deck.ts";

export const PLUGIN_ID = "com.sekkamoyou.topping-enhanced";
export const INFOBAR_LAYOUT = "layouts/mixer-infobar.json";
type InspectorPayload = { event?: string };

// Rendering commands can race with a disappearing key or inspector.
export function settle(promise: Promise<void>): void {
    void promise.catch(() => undefined);
}

export function registerActions(sdk: Pick<typeof streamDeck, "actions" | "devices">, deck: DeckController): void {
    const actions = actionNames.map(kind => new MixerAction(kind, deck));
    for (const action of actions) sdk.actions.registerAction(action);
    sdk.devices.onDeviceDidDisconnect(ev => {
        for (const action of actions) action.cancelPending(ev.device.id);
        deck.forgetDevice(ev.device.id);
    });
}

class MixerAction extends SingletonAction<Settings> {
    override readonly manifestId: string;

    private readonly kind: ActionName;
    private readonly deck: DeckController;
    private readonly pendingLayouts = new Map<string, { device: string; settings: Settings }>();

    constructor(kind: ActionName, deck: DeckController) {
        super();
        this.kind = kind;
        this.deck = deck;
        this.manifestId = `${PLUGIN_ID}.${kind}`;
    }

    private ref(action: KeyAction<Settings> | DialAction<Settings>) {
        return {
            id: action.id, device: action.device?.id ?? "", kind: this.kind, dial: action.controllerType === "Encoder",
            neo: action.device?.type === DeviceType.StreamDeckNeo,
            alert: () => settle(action.showAlert()),
        };
    }

    override onWillAppear(ev: WillAppearEvent<Settings>): void | Promise<void> {
        const action = ev.action;
        if (this.kind === "infobar") {
            if (action.isNeoInfobar()) return this.appearInfobar(action, ev.payload.settings);
            return;
        }
        if (!action.isKey() && !action.isDial()) return;
        this.deck.appear({
            ...this.ref(action),
            image: image => { if (action.isKey()) settle(action.setImage(image)); },
            feedback: value => { if (action.isDial()) settle(action.setFeedback(value)); },
        }, ev.payload.settings);
    }

    private async appearInfobar(action: NeoInfobarAction<Settings>, settings: Settings): Promise<void> {
        const device = action.device?.id ?? "";
        this.deck.infobarAppearing(device);
        const pending = { device, settings };
        this.pendingLayouts.set(action.id, pending);
        try {
            await action.setFeedbackLayout(INFOBAR_LAYOUT);
            if (this.pendingLayouts.get(action.id) !== pending) return;
            this.deck.appear({
                id: action.id, device, kind: "infobar", dial: false, neo: true,
                alert() {}, image() {}, feedback() {},
                infobar: value => settle(action.setFeedback(value)),
            }, pending.settings);
        } catch {
            // A disappearing action may reject layout registration.
        } finally {
            if (this.pendingLayouts.get(action.id) === pending) this.pendingLayouts.delete(action.id);
        }
    }

    cancelPending(device: string): void {
        for (const [id, pending] of this.pendingLayouts)
            if (pending.device === device) this.pendingLayouts.delete(id);
    }

    override onWillDisappear(ev: WillDisappearEvent<Settings>): void {
        this.pendingLayouts.delete(ev.action.id);
        this.deck.disappear(ev.action.id);
    }
    override onDidReceiveSettings(ev: DidReceiveSettingsEvent<Settings>): void {
        const pending = this.pendingLayouts.get(ev.action.id);
        if (pending) pending.settings = ev.payload.settings;
        else this.deck.settings(ev.action.id, ev.payload.settings);
    }
    override onKeyDown(ev: KeyDownEvent<Settings>): void {
        const { payload } = ev;
        this.deck.keyDown(this.ref(ev.action), payload.settings, payload.isInMultiAction,
            payload.isInMultiAction ? payload.userDesiredState : undefined);
    }
    override onKeyUp(ev: KeyUpEvent<Settings>): void { this.deck.keyUp(ev.action.id); }
    override onDialDown(ev: DialDownEvent<Settings>): void {
        if (this.kind === "volume") this.deck.dialDown(this.ref(ev.action), ev.payload.settings);
    }
    override onDialUp(ev: DialUpEvent<Settings>): void {
        if (this.kind === "volume") this.deck.dialUp(this.ref(ev.action), ev.payload.settings);
    }
    override onDialRotate(ev: DialRotateEvent<Settings>): void {
        if (this.kind === "volume") this.deck.dialRotate(this.ref(ev.action), ev.payload.settings, ev.payload.ticks, ev.payload.pressed);
    }
    override onTouchTap(ev: TouchTapEvent<Settings>): void {
        if (this.kind === "volume") this.deck.touch(this.ref(ev.action), ev.payload.settings, ev.payload.hold);
    }
    override onPropertyInspectorDidAppear(ev: PropertyInspectorDidAppearEvent<Settings>): void {
        this.deck.inspectorOpened(ev.action.id);
    }
    override onPropertyInspectorDidDisappear(ev: PropertyInspectorDidDisappearEvent<Settings>): void {
        this.deck.inspectorClosed(ev.action.id);
    }
    override onSendToPlugin(ev: SendToPluginEvent<InspectorPayload, Settings>): void {
        if (record(ev.payload) && ev.payload.event === "getTargets") this.deck.inspectorOpened(ev.action.id);
    }
}
