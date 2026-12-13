import assert from "node:assert/strict";
import { test } from "node:test";
import { setTimeout } from "node:timers/promises";
import { DeviceType } from "@elgato/streamdeck";
import { INFOBAR_LAYOUT, PLUGIN_ID, registerActions } from "../src/adapter.ts";
import { DeckController } from "../src/deck.ts";
import type { View } from "../src/deck.ts";
import type { MixerConnection } from "../src/pipe.ts";
import type { DeckTarget, MixerState, Request, Result, Settings } from "../src/protocol.ts";
import { dialFeedback, faceFor, infobarFeedback, keyImage } from "../src/render.ts";

const svg = (image: string) => Buffer.from(image.split(",")[1]!, "base64").toString("utf8");
const channel = (id: string, name: string, changes: Partial<DeckTarget> = {}): DeckTarget => ({
    id, name, available: true, writable: true, db: 0, muted: false, off: false, minDb: -60, maxDb: 12, peak: -18,
    ...changes,
});
const state = (targets: DeckTarget[], online = true, locked = false): MixerState => ({ online, locked, targets });

class FakeMixer implements MixerConnection {
    state: MixerState | null = null;
    readonly requests: Request[] = [];
    private listener?: (state: MixerState | null) => void;

    request(request: Request): Promise<Result> {
        this.requests.push(request);
        return Promise.resolve({ ok: true });
    }
    subscribe(fn: (state: MixerState | null) => void): () => void {
        this.listener = fn;
        return () => { this.listener = undefined; };
    }
    publish(value: MixerState | null): void {
        this.state = value;
        this.listener?.(value);
    }
}

test("compact Neo faces show actions and steps even before a target is selected", () => {
    const row = channel("virtual:0", "Virt Out 1/2", { db: -5, peakL: -18, peakR: -40 });
    const data = state([row]);
    const settings = { displayMode: "compact", mode: "down", value: 3 } as const;
    const withoutSelection = svg(keyImage(faceFor("volume", settings, undefined, false, data, "en")));
    assert.match(withoutSelection, /data-icon="minus"/);
    assert.match(withoutSelection, />3 dB</);
    assert.doesNotMatch(withoutSelection, /data-lane/);
    const compact = svg(keyImage(faceFor("volume", settings, row.id, true, data, "en")));
    assert.equal(compact, withoutSelection);

    const detail = svg(keyImage(faceFor("volume", { ...settings, displayMode: "detail" }, row.id, true, data, "en")));
    assert.match(detail, />V1\/2</);
    assert.match(detail, />-5 dB</);
    assert.match(detail, />−3 dB</);
    assert.match(detail, /data-icon="minus"/);
    const dial = dialFeedback(faceFor("volume", settings, row.id, true, data, "en", true, { compact: true }));
    assert.equal(dial.value, "-5 dB");
    assert.ok(dial.indicator > 0);
});

test("selection, mute, boost, custom icon and abbreviated defaults have distinct faces", () => {
    const target = channel("virtual:0", "Discord", { db: 5 });
    const selected = (row: DeckTarget, settings: Settings = {}) =>
        svg(keyImage(faceFor("select", { displayMode: "compact", ...settings }, row.id, true, state([row]), "en")));
    assert.match(selected(target), /fill="#85efd7"/);
    assert.match(selected(target), /data-icon="chat"/);
    assert.match(selected(target, { alias: "Main & Voice", icon: "mic" }), /data-icon="mic"/);
    assert.match(selected(target, { alias: "Main & Voice" }), />Main &amp; [^<]*…</);
    assert.match(selected({ ...target, name: "Virt Out 1/2" }), />V1\/2</);
    assert.match(selected(channel("bus:0", "Playback 1/2")), />P1\/2</);
    assert.match(selected(channel("hwloop:2:r", "Loopback 5+6 · R")), />LB5\+6 · R</);
    const muted = { ...target, muted: true };
    assert.match(selected(muted), /fill="#ce303d"[\s\S]+stroke="#85efd7"/);
    assert.match(selected(muted), />MUTED</);
    const unselectedMuted = svg(keyImage(faceFor("select", {}, target.id, false, state([muted]), "en")));
    assert.match(unselectedMuted, /style="color:#ff717c"/);
    const activeMute = svg(keyImage(faceFor("mute", { displayMode: "compact" }, target.id, false, state([muted]), "en")));
    assert.match(activeMute, /fill="#ce303d"[\s\S]+data-icon="silence"/);
    const boosted = svg(keyImage(faceFor("select", {}, target.id, false, state([target]), "en")));
    assert.match(boosted, /fill="#ffbe65">\+5 dB</);
});

test("infobar and fixed meter keep real L/R independent and use one lane for legacy aggregate peaks", () => {
    const target = channel("loopback:2", "Virt In 5/6", { db: 3, peakL: -15, peakR: -48 });
    const render = (row: DeckTarget) => svg(infobarFeedback(row.id, {}, state([row]), "en").canvas);
    const result = render(target);
    assert.match(result, /width="232" height="50"/);
    assert.match(result, />In 5\/6<.*>Loopback<.*fill="#ffbe65">\+3 dB</);
    assert.match(result, /data-lane="L" data-lit="13"/);
    assert.match(result, /data-lane="R" data-lit="3"/);
    assert.doesNotMatch(result, /dBFS/);
    const fixed = svg(keyImage(faceFor("meter", { displayMode: "compact" }, target.id, false, state([target]), "en")));
    assert.match(fixed, /data-lane="L" data-lit="7"/);
    assert.match(fixed, /data-lane="R" data-lit="2"/);
    assert.doesNotMatch(fixed, /dBFS/);

    const partial = render({ ...target, peakL: null });
    assert.match(partial, /data-lane="L" data-lit="0"/);
    assert.match(partial, /data-lane="R" data-lit="3"/);
    const legacy = render({ ...target, peakL: undefined, peakR: undefined });
    assert.match(legacy, /data-lane="mono" data-lit="[1-9]/);
    assert.doesNotMatch(legacy, /data-lane="[LR]"/);
    assert.match(render({ ...target, muted: true }), />MUTED</);
    const locked = svg(infobarFeedback("output:0", {}, state([channel("output:0", "Main")], true, true), "ko").canvas);
    assert.match(locked, />잠김</);
});

test("Neo auto layout follows the Infobar, and selection identity survives repeated aliases and reconnect", async t => {
    const mixer = new FakeMixer();
    const deck = new DeckController(mixer, "en", () => {});
    t.after(() => deck.stop());
    const targetA = channel("virtual:0", "Discord", { peakL: -15, peakR: -48 });
    const targetB = channel("virtual:1", "Music", { peakL: -54, peakR: -12 });
    mixer.publish(state([targetA, targetB]));
    const views = new Map<string, string>();
    const makeView = (id: string, kind: View["kind"], device = "neo"): View => ({
        id, kind, device, neo: device === "neo", dial: false, alert() {},
        feedback() {}, image: image => views.set(id, svg(image)), infobar: payload => views.set(id, svg(payload.canvas)),
    });
    const appear = (id: string, kind: View["kind"], settings: Settings, device?: string) => {
        const view = makeView(id, kind, device);
        deck.appear(view, settings);
        return view;
    };
    const press = (view: View, settings: Settings) => {
        deck.keyDown(view, settings);
        deck.keyUp(view.id);
    };
    const settingsA = { target: targetA.id, alias: "Same" };
    const settingsB = { target: targetB.id, alias: "Same" };
    const a = appear("select-a", "select", settingsA);
    const b = appear("select-b", "select", settingsB);
    const vol = appear("shared", "volume", { target: "selected", mode: "down" });
    const override = appear("detail", "volume", { target: "selected", displayMode: "detail" });
    appear("other-device", "volume", { target: targetA.id }, "another-deck");

    press(a, settingsA);
    const detailed = views.get(vol.id)!;
    assert.match(detailed, />Discord</);
    appear("neo-display", "infobar", {});
    assert.doesNotMatch(views.get(vol.id)!, />Discord</);
    assert.match(views.get(override.id)!, />Discord</);
    assert.match(views.get("other-device")!, />Discord</);
    assert.match(views.get("neo-display")!, />Same<.*data-lane="L" data-lit="13"/);
    assert.match(views.get(a.id)!, /<rect width="84" height="84" rx="8" fill="#85efd7"/);
    assert.doesNotMatch(views.get(b.id)!, /<rect width="84" height="84" rx="8" fill="#85efd7"/);

    press(b, settingsB);
    assert.match(views.get("neo-display")!, />Same<.*data-lane="L" data-lit="1"/);
    assert.doesNotMatch(views.get(a.id)!, /<rect width="84" height="84" rx="8" fill="#85efd7"/);
    assert.match(views.get(b.id)!, /<rect width="84" height="84" rx="8" fill="#85efd7"/);
    const settingsEdited = { ...settingsB, alias: "Music Bus" };
    deck.settings(b.id, settingsEdited);
    assert.match(views.get("neo-display")!, />Music Bus</);
    deck.settings("neo-display", { target: targetA.id });
    assert.match(views.get("neo-display")!, />Discord</);
    deck.settings("neo-display", { target: "selected" });
    assert.deepEqual(mixer.requests, [], "selecting and changing the alias are local display actions");
    press(vol, { target: "selected", mode: "down" });
    assert.deepEqual(mixer.requests, [{ op: "adjust", target: targetB.id, value: -1 }]);

    mixer.publish(null);
    await setTimeout(140);
    assert.match(views.get("neo-display")!, />Offline<.*data-lane="L" data-lit="0"/);
    mixer.publish(state([targetA]));
    await setTimeout(140);
    assert.match(views.get("neo-display")!, />Music Bus<.*>Unav/);
    press(vol, { target: "selected", mode: "down" });
    assert.equal(mixer.requests.length, 1, "the stale selection never controls a different target");

    mixer.publish(state([targetA, targetB]));
    await setTimeout(140);
    assert.match(views.get("neo-display")!, />Music Bus<.*data-lane="L" data-lit="1"/);
    deck.disappear("neo-display");
    assert.match(views.get(vol.id)!, />Volume<.*>Pick target</);
});

test("Auto control faces keep the target visible unless the active Infobar shows that target", t => {
    const mixer = new FakeMixer();
    const deck = new DeckController(mixer, "en", () => {});
    t.after(() => deck.stop());
    const chat = channel("virtual:0", "Discord");
    const music = channel("virtual:1", "Music");
    mixer.publish(state([chat, music]));
    const rendered = new Map<string, string>();
    const appear = (id: string, kind: View["kind"], settings: Settings) => {
        const view = {
            id, kind, device: "neo", neo: true, dial: false, alert() {}, feedback() {},
            image: (image: string) => rendered.set(id, svg(image)),
            infobar: ({ canvas }: { canvas: string }) => rendered.set(id, svg(canvas)),
        };
        deck.appear(view, settings);
        return view;
    };
    const select = appear("select", "select", { target: chat.id });
    const sharedSettings: Settings = { target: "selected", mode: "down" };
    const fixedSettings: Settings = { target: music.id };
    const shared = appear("shared", "volume", sharedSettings);
    appear("shared-mute", "mute", { target: "selected" });
    const fixed = appear("fixed", "volume", fixedSettings);
    appear("infobar", "infobar", { target: music.id });
    deck.keyDown(select, { target: chat.id });
    deck.keyUp(select.id);
    assert.match(rendered.get("infobar")!, />Music</);
    assert.match(rendered.get("shared")!, />Discord</);
    assert.match(rendered.get("shared-mute")!, />Discord</);
    assert.doesNotMatch(rendered.get("fixed")!, />Music</);

    deck.settings("infobar", { target: "selected" });
    assert.match(rendered.get("infobar")!, />Discord</);
    assert.doesNotMatch(rendered.get("shared")!, />Discord</);
    assert.doesNotMatch(rendered.get("shared-mute")!, />Discord</);
    assert.match(rendered.get("fixed")!, />Music</);

    deck.keyDown(shared, sharedSettings);
    deck.keyDown(fixed, fixedSettings);
    assert.deepEqual(mixer.requests, [
        { op: "adjust", target: chat.id, value: -1 }, { op: "adjust", target: music.id, value: 1 },
    ]);
});

test("Infobar uses an unambiguous visible alias without changing the selected ID on page changes", async t => {
    const mixer = new FakeMixer();
    const deck = new DeckController(mixer, "en", () => {});
    t.after(() => deck.stop());
    const target = channel("virtual:0", "Discord");
    const other = channel("virtual:1", "Music");
    mixer.publish(state([target, other]));
    let infobar = "";
    const view = (id: string, kind: View["kind"]): View => ({
        id, kind, device: "neo", neo: true, dial: false, alert() {}, feedback() {}, image() {},
        infobar: ({ canvas }) => { infobar = svg(canvas); },
    });
    const chat = { target: target.id, alias: "Chat" };
    const voice = { target: target.id, alias: "Voice" };
    const source = view("previous-page", "select");
    deck.appear(source, chat);
    deck.appear(view("infobar", "infobar"), {});
    const shared = view("shared-volume", "volume");
    deck.appear(shared, { target: "selected" });
    deck.keyDown(source, chat);
    deck.keyUp(source.id);
    assert.match(infobar, />Chat</);
    deck.disappear(source.id);
    assert.match(infobar, />Pick target</);

    const current = view("current-page", "select");
    deck.appear(current, voice);
    await setTimeout(180);
    assert.match(infobar, />Voice</);
    const edited = { ...voice, alias: "Call" };
    deck.settings(current.id, edited);
    assert.match(infobar, />Call</);
    deck.appear(view("another-label", "select"), chat);
    assert.match(infobar, />Pick target</, "an ambiguous carried selection requires an explicit choice");
    deck.keyDown(current, edited);
    deck.keyUp(current.id);
    deck.disappear("another-label");
    assert.match(infobar, />Call</);
    deck.settings("current-page", { target: other.id, alias: "Music" });
    assert.match(infobar, />Discord</, "editing a selector to a different ID does not change selection");

    deck.keyDown(shared, { target: "selected" });
    assert.deepEqual(mixer.requests, [{ op: "adjust", target: target.id, value: 1 }]);
});

test("Detail Volume shows direction and mute, and full English Unavailable fits on key faces", () => {
    const muted = channel("virtual:0", "Discord", { db: -8, muted: true });
    const data = state([muted]);
    const key = (mode: string, id?: string, source = data) =>
        svg(keyImage(faceFor("volume", { mode, displayMode: "detail" }, id, false, source, "en")));
    assert.match(key("down", muted.id), /data-icon="minus".*>−1 dB<.*>MUTED<.*>-8 dB</);
    assert.match(key("up", muted.id), /data-icon="plus".*>\+1 dB<.*>MUTED/);
    assert.match(key("down"), /data-icon="minus".*>−1 dB</);
    assert.match(key("up"), /data-icon="plus".*>\+1 dB</);

    const missing = state([{ ...muted, available: false }]);
    for (const action of ["volume", "mute", "select", "meter"] as const) {
        for (const displayMode of ["compact", "detail"] as const) {
            const tile = svg(keyImage(faceFor(action, { displayMode }, muted.id, false, missing, "en")));
            assert.match(tile, />Unavailable</);
            if (displayMode === "detail" || action === "meter" || action === "select")
                assert.match(tile, />Discord</, "show the target name");
        }
    }
});

test("SDK Neo callback waits for each layout, preserves intervening settings, and ignores cancelled layouts", async t => {
    const mixer = new FakeMixer();
    const deck = new DeckController(mixer, "en", () => {});
    t.after(() => deck.stop());
    mixer.publish(state([channel("virtual:0", "Discord"), channel("virtual:1", "Music")]));
    type Action = Parameters<Parameters<typeof registerActions>[0]["actions"]["registerAction"]>[0];
    const actions = new Map<string, Action>();
    let disconnect: ((event: { device: { id: string } }) => void) | undefined;
    registerActions({
        actions: { registerAction: (action: Action) => actions.set(action.manifestId!, action) },
        devices: { onDeviceDidDisconnect: (callback: typeof disconnect) => { disconnect = callback; } },
    } as unknown as Parameters<typeof registerActions>[0], deck);
    const controller = actions.get(PLUGIN_ID + ".infobar")!;
    const order: string[] = [];
    const deferred: Array<() => void> = [];
    const fake = {
        id: "infobar", device: { id: "neo", type: DeviceType.StreamDeckNeo },
        isNeoInfobar: () => true,
        setFeedbackLayout: (name: string) => {
            assert.equal(name, INFOBAR_LAYOUT);
            order.push("layout");
            return new Promise<void>(resolve => deferred.push(resolve));
        },
        setFeedback: async ({ canvas }: { canvas: string }) => {
            order.push(svg(canvas).includes(">Music<") ? "music" : "unexpected feedback");
        },
    };
    const event = { action: fake, payload: { settings: { target: "virtual:0" } } };
    const first = controller.onWillAppear?.(event as never);
    controller.onWillDisappear?.(event as never);
    const next = controller.onWillAppear?.(event as never);
    controller.onDidReceiveSettings?.({ action: fake, payload: { settings: { target: "virtual:1" } } } as never);
    assert.deepEqual(order, ["layout", "layout"]);
    deferred.shift()!();
    await first;
    assert.deepEqual(order, ["layout", "layout"]);
    deferred.shift()!();
    await next;
    assert.deepEqual(order, ["layout", "layout", "music"]);

    const final = controller.onWillAppear?.(event as never);
    disconnect?.({ device: fake.device });
    deferred.shift()!();
    await final;
    assert.deepEqual(order, ["layout", "layout", "music", "layout"]);
    assert.deepEqual(mixer.requests, []);
});


test("adapter Infobar-only replacement preserves the same selection and cancels holds", { concurrency: true }, async t => {
    await Promise.all([true, false].map(arrivesFirst =>
        t.test(arrivesFirst ? "arrival first" : "disappearance first with delayed layout", async t => {
            const mixer = new FakeMixer();
            const deck = new DeckController(mixer, "en", () => {}, 5, 5);
            t.after(() => deck.stop());
            mixer.publish(state([channel("virtual:0", "Discord")]));

            type Action = Parameters<Parameters<typeof registerActions>[0]["actions"]["registerAction"]>[0];
            const actions = new Map<string, Action>();
            registerActions({
                actions: { registerAction: (action: Action) => actions.set(action.manifestId!, action) },
                devices: { onDeviceDidDisconnect: () => {} },
            } as unknown as Parameters<typeof registerActions>[0], deck);

            const device = { id: "neo", type: DeviceType.StreamDeckNeo };
            const inputs = new Map<string, string>();
            const bars = new Map<string, string>();
            function key(id: string, kind: "select" | "volume", settings: Settings) {
                const action = actions.get(PLUGIN_ID + "." + kind)!;
                const fake = {
                    id, device, controllerType: "Keypad", isKey: () => true, isDial: () => false,
                    showAlert: async () => {},
                    setImage: async (image: string) => { inputs.set(id, Buffer.from(image.split(",")[1]!, "base64").toString("utf8")); },
                };
                const event = { action: fake, payload: { settings, isInMultiAction: false } };
                action.onWillAppear?.(event as never);
                return { down: () => action.onKeyDown?.(event as never), up: () => action.onKeyUp?.(event as never) };
            }

            const infobar = actions.get(PLUGIN_ID + ".infobar")!;
            function bar(id: string, layout: Promise<void>) {
                return { action: {
                    id, device, isNeoInfobar: () => true,
                    setFeedbackLayout: (name: string) => { assert.equal(name, INFOBAR_LAYOUT); return layout; },
                    setFeedback: async ({ canvas }: { canvas: string }) => {
                        bars.set(id, Buffer.from(canvas.split(",")[1]!, "base64").toString("utf8"));
                    },
                }, payload: { settings: { target: "selected" } } };
            }

            const select = key("select", "select", { target: "virtual:0" });
            const held = key("held", "volume", { target: "selected", repeat: true, displayMode: "detail" });
            const fresh = key("fresh", "volume", { target: "selected", mode: "down" });
            const old = bar("old", Promise.resolve());
            await infobar.onWillAppear?.(old as never);
            select.down();
            select.up();
            assert.match(bars.get("old")!, />Discord<.*>Playback</);

            let finishLayout!: () => void;
            const replacement = bar("replacement", new Promise<void>(resolve => { finishLayout = resolve; }));
            held.down();
            if (!arrivesFirst) infobar.onWillDisappear?.(old as never);
            const pending = infobar.onWillAppear?.(replacement as never);
            if (arrivesFirst) {
                finishLayout();
                await pending;
                infobar.onWillDisappear?.(old as never);
            }
            fresh.down();
            fresh.up();
            assert.match(inputs.get("held")!, />Pick target</);
            await setTimeout(170);
            assert.equal(mixer.requests.length, 1, "the quiet period alone cannot allow writes while the type of change is unresolved");

            await setTimeout(910);
            assert.match(inputs.get("held")!, />Discord</, "the exact live selector retains selection after a display-only replacement");
            if (!arrivesFirst) {
                assert.equal(bars.has("replacement"), false);
                finishLayout();
                await pending;
            }
            assert.match(bars.get("replacement")!, />Discord<.*>Playback</);

            held.down();
            await setTimeout(30);
            assert.deepEqual(mixer.requests, [{ op: "adjust", target: "virtual:0", value: 1 }],
                "the original hold neither resumes nor fires again before release");
            held.up();
            fresh.down();
            fresh.up();
            assert.deepEqual(mixer.requests.at(-1), { op: "adjust", target: "virtual:0", value: -1 });
            assert.equal(mixer.requests.length, 2);
        })));
});
