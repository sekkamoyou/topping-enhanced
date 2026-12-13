import assert from "node:assert/strict";
import { test } from "node:test";
import { setImmediate, setTimeout } from "node:timers/promises";
import { PLUGIN_ID, registerActions } from "../src/adapter.ts";
import { DeckController } from "../src/deck.ts";
import type { ActionRef, TargetList } from "../src/deck.ts";
import type { MixerConnection } from "../src/pipe.ts";
import type { DeckTarget, MixerState, Request, Result, Settings } from "../src/protocol.ts";
import { dialFeedback, faceFor, keyImage } from "../src/render.ts";

const level = (id: string, name = id, available = true): DeckTarget => ({
    id, name, available, writable: true, db: -3, muted: false, off: false, minDb: -60, maxDb: 12, peak: -18,
});
const state = (targets: DeckTarget[], locked = false): MixerState => ({ online: true, locked, targets });

class FakeMixer implements MixerConnection {
    state: MixerState | null = null;
    commands: Request[] = [];
    result: Promise<Result> = Promise.resolve({ ok: true });
    private listener?: (snapshot: MixerState | null) => void;

    request(command: Request): Promise<Result> {
        this.commands.push(command);
        return this.result;
    }
    subscribe(listener: (snapshot: MixerState | null) => void) {
        this.listener = listener;
        return () => { this.listener = undefined; };
    }
    publish(snapshot: MixerState | null) {
        this.state = snapshot;
        this.listener?.(snapshot);
    }
}

type Action = Parameters<Parameters<typeof registerActions>[0]["actions"]["registerAction"]>[0];
const ref = (id: string, kind: ActionRef["kind"] = "volume", device = "deck-a", alert = () => {}): ActionRef =>
    ({ id, kind, device, dial: false, alert });
const press = (deck: DeckController, action: ActionRef, settings: Settings, multi = false) => {
    deck.keyDown(action, settings, multi);
    deck.keyUp(action.id);
};

test("registered SDK actions handle keys and keep selections scoped to the Deck", async t => {
    const mixer = new FakeMixer();
    const deck = new DeckController(mixer, "en", () => {});
    t.after(() => deck.stop());
    const actions = new Map<string, Action>();
    const sdk = {
        actions: { registerAction: (action: Action) => { assert.ok(action.manifestId); actions.set(action.manifestId, action); } },
        devices: { onDeviceDidDisconnect: () => {} },
    };
    registerActions(sdk as unknown as Parameters<typeof registerActions>[0], deck);
    assert.deepEqual([...actions.keys()], ["volume", "mute", "select", "meter", "gate", "window", "infobar"].map(suffix => PLUGIN_ID + "." + suffix));
    mixer.publish(state([
        level("virtual:0"), level("virtual:1"), level("send:11"),
        { id: "gate:aux", name: "AUX", available: true, writable: true, enabled: true, peak: null },
    ], true));
    const alerts: string[] = [];
    function key(suffix: string, id: string, device: string, settings: Settings, isInMultiAction = false, userDesiredState?: number) {
        const action = actions.get(PLUGIN_ID + "." + suffix)!;
        const fake = {
            action: { id, device: { id: device }, controllerType: "Keypad", showAlert: async () => { alerts.push(id); } },
            payload: { settings, isInMultiAction, userDesiredState },
        };
        action.onKeyDown?.(fake as never);
        action.onKeyUp?.(fake as never);
    }

    key("select", "select-a", "deck-a", { target: "virtual:0" });
    key("select", "select-b", "deck-b", { target: "virtual:1" });
    key("volume", "vol-a", "deck-a", { target: "selected", mode: "down", value: 2 });
    key("volume", "vol-b", "deck-b", { target: "selected", mode: "set", value: 24 });
    key("meter", "level", "deck-b", { target: "selected" });
    key("mute", "mute-b", "deck-b", { target: "selected" }, true);
    key("mute", "mute-b", "deck-b", { target: "selected", mode: "toggle" }, true);
    key("mute", "mute-b", "deck-b", { target: "selected", mode: "on" }, true);
    key("mute", "mute-b", "deck-b", { target: "selected", mode: "off" }, true);
    key("mute", "mute-b", "deck-b", { target: "selected", mode: "toggle" }, true, 1);
    key("mute", "mute-b", "deck-b", { target: "selected", mode: "toggle" }, true, 0);
    key("mute", "invalid-state", "deck-b", { target: "selected" }, true, 2);
    key("gate", "gate-a", "deck-a", { target: "gate:aux", mode: "off" });
    key("window", "window", "deck-a", { mode: "hide" });
    mixer.publish({ ...mixer.state!, locked: false });
    key("gate", "gate-a", "deck-a", { target: "gate:aux", mode: "off" });
    key("gate", "gate-a", "deck-a", { target: "gate:aux", mode: "toggle" }, true);
    key("gate", "gate-a", "deck-a", { target: "gate:aux", mode: "off" }, true, 1);
    key("window", "window", "deck-a", { mode: "show" });
    assert.deepEqual(mixer.commands, [
        { op: "adjust", target: "virtual:0", value: -2 },
        { op: "set", target: "virtual:1", value: 12 },
        { op: "toggleMute", target: "virtual:1" },
        { op: "toggleMute", target: "virtual:1" },
        { op: "mute", target: "virtual:1", value: true },
        { op: "mute", target: "virtual:1", value: false },
        { op: "mute", target: "virtual:1", value: true },
        { op: "mute", target: "virtual:1", value: false },
        { op: "hide" },
        { op: "gate", target: "gate:aux", value: false },
        { op: "toggleGate", target: "gate:aux" },
        { op: "gate", target: "gate:aux", value: true },
        { op: "show" },
    ]);
    assert.equal(mixer.state?.targets[1]?.db, -3);
    assert.equal(mixer.state?.targets[1]?.muted, false);

    const volume = actions.get(PLUGIN_ID + ".volume")!;
    const encoder = {
        action: {
            id: "encoder", device: { id: "deck-a" }, controllerType: "Encoder", showAlert: async () => { alerts.push("encoder"); },
        },
        payload: { settings: { target: "virtual:0" }, ticks: 1, pressed: false },
    };
    mixer.result = Promise.resolve({ ok: false, error: "busy" });
    key("volume", "busy-key", "deck-a", { target: "selected" });
    volume.onDialRotate?.(encoder as never);
    await setImmediate();
    assert.deepEqual(alerts, ["invalid-state", "gate-a", "busy-key", "encoder"]);
});

test("linked and side targets never silently retarget, and PI retains exact IDs", t => {
    const mixer = new FakeMixer();
    const inspector: Array<[string, TargetList]> = [];
    const deck = new DeckController(mixer, "en", (id, data) => inspector.push([id, data]));
    t.after(() => deck.stop());
    const label = "Headphone & <mix>";
    const targets = (linked: boolean) => [
        level("output:0", label, linked), level("output:0:l", label + " · L", !linked), level("output:0:r", label + " · R", !linked),
        level("hwloop:2", "Loopback 5+6", linked), level("hwloop:2:l", "Loopback 5+6 · L", !linked),
    ];
    mixer.publish(state(targets(true)));
    deck.inspectorOpened("pi-a");
    const mute = ref("mute", "mute");
    let rejectedSelection = 0;
    const select = ref("select", "select", "deck-a", () => { rejectedSelection++; });
    press(deck, select, { target: "hwloop:2" });
    press(deck, select, { target: "output:0:l" });
    press(deck, mute, { target: "selected" });
    mixer.publish(state(targets(false)));
    press(deck, select, { target: "output:0:l" });
    press(deck, mute, { target: "selected" });
    press(deck, mute, { target: "output:0" });
    press(deck, mute, { target: "hwloop:2" });
    press(deck, mute, { target: "hwloop:2:l" });
    const changedPeak = targets(false).map(target => ({ ...target, peak: -11, peakL: -11, peakR: -70 }));
    mixer.publish(state(changedPeak));
    assert.equal(inspector.length, 2, "peak-only updates are not sent to the inspector");
    assert.deepEqual(inspector[1]?.[1].targets.map(target => [target.id, target.available]), [
        ["output:0", false], ["output:0:l", true], ["output:0:r", true], ["hwloop:2", false], ["hwloop:2:l", true],
    ]);
    mixer.publish(state(targets(true)));
    press(deck, select, { target: "output:0:r" });
    press(deck, mute, { target: "selected" });
    assert.equal(rejectedSelection, 2);
    assert.deepEqual(mixer.commands, [
        { op: "toggleMute", target: "hwloop:2" },
        { op: "toggleMute", target: "output:0:l" },
        { op: "toggleMute", target: "hwloop:2:l" },
    ]);
});

test("encoder turns, press-to-mute and touch reset use the right operations", async t => {
    const mixer = new FakeMixer();
    const deck = new DeckController(mixer, "en", () => {});
    t.after(() => deck.stop());
    mixer.publish(state([level("stream")]));
    let alerts = 0;
    const dial = { ...ref("dial", "volume", "deck-a", () => { alerts++; }), dial: true };
    const settings = { target: "stream", resetDb: -8 };
    deck.dialRotate(dial, settings, 2, false);
    deck.dialDown(dial, settings);
    deck.dialRotate(dial, settings, -2, true);
    deck.dialUp(dial, settings);
    deck.dialDown(dial, settings);
    deck.dialUp(dial, settings);
    deck.touch(dial, settings, false);
    deck.touch(dial, settings, true);
    deck.dialDown(dial, settings);
    mixer.publish(null);
    mixer.publish(state([level("stream")]));
    deck.dialUp(dial, settings);
    mixer.result = Promise.resolve({ ok: false, error: "busy" });
    deck.dialDown(dial, settings);
    deck.dialRotate(dial, settings, 1, true);
    deck.dialUp(dial, settings);
    mixer.result = Promise.resolve({ ok: true });
    deck.dialDown(dial, settings);
    deck.dialUp(dial, settings);
    await setImmediate();
    assert.equal(alerts, 2, "cancelled click and failed turn alert; the next click still mutes");
    assert.deepEqual(mixer.commands, [
        { op: "adjust", target: "stream", value: 2 },
        { op: "adjust", target: "stream", value: -10 },
        { op: "toggleMute", target: "stream" },
        { op: "set", target: "stream", value: -8 },
        { op: "adjust", target: "stream", value: 5 },
        { op: "toggleMute", target: "stream" },
    ]);
});

test("held keys wait for acknowledgement and stop on key up or reconnect", async t => {
    const mixer = new FakeMixer();
    const deck = new DeckController(mixer, "en", () => {}, 5, 5, 5000);
    t.after(() => deck.stop());
    const action = ref("repeat");
    const settings = { target: "virtual:0", mode: "down", repeat: true };
    deck.appear({ ...action, image() {}, feedback() {} }, settings);
    mixer.publish(state([level("virtual:0")]));
    let acknowledge: (result: Result) => void = () => {};
    mixer.result = new Promise(resolve => { acknowledge = resolve; });

    deck.keyDown(action, settings);
    deck.keyDown(action, settings);
    await setTimeout(20);
    assert.equal(mixer.commands.length, 1);
    mixer.publish(null);
    acknowledge({ ok: true });
    mixer.publish(state([level("virtual:0")]));
    await setTimeout(20);
    assert.equal(mixer.commands.length, 1, "disconnect cancels the old hold");

    deck.keyUp(action.id);
    deck.keyDown(action, settings);
    for (let n = 0; n < 100 && mixer.commands.length < 3; n++) await setTimeout(5);
    assert.ok(mixer.commands.length >= 3, "a new hold repeats after acknowledgement");
    deck.keyUp(action.id);
    const released = mixer.commands.length;
    await setTimeout(20);
    assert.equal(mixer.commands.length, released);

    deck.keyDown(action, settings);
    mixer.publish(state([level("virtual:0", "Virtual", false)]));
    mixer.publish(state([level("virtual:0")]));
    await setTimeout(20);
    assert.equal(mixer.commands.length, released + 1, "temporarily unavailable targets cancel repeat");
});

test("a rejected repeat alerts once and is not retried while the key stays down", async t => {
    const mixer = new FakeMixer();
    const deck = new DeckController(mixer, "en", () => {}, 10, 5);
    t.after(() => deck.stop());
    let alerts = 0;
    const view = { ...ref("repeat", "volume", "deck-a", () => { alerts++; }), image() {}, feedback() {} };
    const settings = { target: "virtual:0", repeat: true };
    mixer.publish(state([level("virtual:0")]));
    deck.appear(view, settings);
    deck.keyDown(view, settings);
    mixer.result = Promise.resolve({ ok: false, error: "busy" });
    for (let n = 0; n < 100 && !alerts; n++) await setTimeout(5);
    assert.equal(alerts, 1);
    mixer.result = Promise.resolve({ ok: true });
    await setTimeout(25);
    assert.equal(mixer.commands.length, 2);
    assert.equal(alerts, 1);
});

test("incompatible targets render unavailable and cannot be commanded through a shared key", t => {
    const mixer = new FakeMixer();
    const deck = new DeckController(mixer, "en", () => {});
    t.after(() => deck.stop());
    const snapshot = state([level("virtual:0"), { ...level("gate:aux"), enabled: true }]);
    mixer.publish(snapshot);
    let alerts = 0;
    for (const [kind, id] of [["volume", "gate:aux"], ["mute", "gate:aux"], ["gate", "virtual:0"], ["meter", "gate:aux"]] as const) {
        press(deck, ref("select", "select"), { target: id });
        press(deck, ref(kind, kind, "deck-a", () => { alerts++; }), { target: "selected" });
        const face = faceFor(kind, {}, id, true, snapshot, "en");
        assert.deepEqual([face.status, face.detail, face.level], ["Unavailable", "", null]);
    }
    assert.equal(alerts, 3, "the meter is display-only");
    assert.deepEqual(mixer.commands, []);
});

test("long names retain distinct direction labels on keys and dials", () => {
    const name = "국제공동방송송출용볼륨장치";
    const snapshot = state([level("output:0:l", name + " · L"), level("output:0:r", name)]);
    for (const side of ["L", "R"]) {
        const id = "output:0:" + side.toLowerCase();
        const face = faceFor("volume", {}, id, false, snapshot, "en");
        const title = dialFeedback(face).title;
        const svg = Buffer.from(keyImage(face).split(",")[1]!, "base64").toString("utf8");
        assert.ok(title.endsWith("… · " + side));
        assert.ok(svg.includes("… · " + side + "</text>"));
        const hiddenName = faceFor("volume", { showName: false }, id, false, snapshot, "ko");
        assert.equal(dialFeedback(hiddenName).title, "볼륨 · " + side);
    }
});

test("rendering preserves false settings and unknown peaks, and escapes endpoint names", () => {
    const snapshot = state([level("virtual:0", "<A&B>")]);
    const full = faceFor("volume", {}, "virtual:0", false, snapshot, "en");
    assert.match(full.detail, /-3 dB/);
    assert.ok(full.level);
    const hidden = faceFor("volume", { showName: false, showDb: false, meter: false }, "virtual:0", false, snapshot, "ko");
    assert.deepEqual([hidden.title, hidden.detail, hidden.level], ["볼륨", "", null]);
    snapshot.targets[0]!.peak = null;
    const meter = faceFor("meter", {}, "virtual:0", false, snapshot, "ko");
    assert.equal(meter.level, null);
    assert.doesNotMatch(meter.detail, /dB/);

    const image = keyImage(full);
    assert.equal(keyImage(full), image);
    const svg = Buffer.from(image.split(",")[1]!, "base64").toString("utf8");
    assert.match(svg, /&lt;A&amp;B&gt;/);
    assert.doesNotMatch(svg, /<A&B>/);
});
