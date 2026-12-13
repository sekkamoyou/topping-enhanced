import assert from "node:assert/strict";
import { test } from "node:test";
import { setTimeout } from "node:timers/promises";
import { DeckController } from "../src/deck.ts";
import type { View } from "../src/deck.ts";
import type { MixerConnection } from "../src/pipe.ts";
import type { DeckTarget, MixerState, Request, Result, Settings } from "../src/protocol.ts";

const markup = (image: string) => Buffer.from(image.split(",")[1]!, "base64").toString("utf8");
const row = (id: string, name: string, db: number, peakL: number, peakR: number): DeckTarget => ({
    id, name, db, peakL, peakR, peak: Math.max(peakL, peakR), muted: false, off: false, available: true, writable: true,
    minDb: -60, maxDb: 12,
});

function fixture() {
    const targets = [
        row("virtual:1", "Discord", -2, -18, -32),
        row("virtual:2", "Game", -4, -20, -28),
        row("send:1", "Discord", -8, -42, -13),
        row("send:2", "Game", -12, -36, -27),
    ];
    const commands: Request[] = [];
    const rendered = new Map<string, string>();
    const alerts: string[] = [];
    const mixer: MixerConnection = {
        state: { online: true, locked: true, targets } satisfies MixerState,
        request(request: Request): Promise<Result> {
            commands.push(request);
            return Promise.resolve({ ok: true });
        },
        subscribe: () => () => {},
    };
    const deck = new DeckController(mixer, "en", () => {}, 5, 5);
    function appear(id: string, kind: View["kind"], settings: Settings, device = "neo") {
        const view: View = {
            id, kind, device, dial: false, neo: device !== "deck-plus",
            alert: () => alerts.push(id),
            image: image => rendered.set(id, markup(image)),
            feedback: feedback => rendered.set(id, feedback.title),
            infobar: feedback => rendered.set(id, markup(feedback.canvas)),
        };
        deck.appear(view, settings);
        return view;
    }
    function press(view: View, settings: Settings) {
        deck.keyDown(view, settings);
        deck.keyUp(view.id);
    }
    return { deck, appear, press, commands, rendered, alerts, targets };
}

test("a visible Neo Infobar and shared keys follow the same slot in either lifecycle order", async t => {
    const { deck, appear, press, commands, rendered } = fixture();
    t.after(() => deck.stop());
    const playback = { target: "virtual:1" };
    const send = { target: "send:1" };
    const playSelect = appear("play-select", "select", playback);
    appear("bar", "infobar", { target: "selected" });
    const downSettings = { target: "selected", mode: "down" };
    const down = appear("down", "volume", downSettings);
    const muteSettings = { target: "selected" };
    const mute = appear("mute", "mute", muteSettings);
    press(playSelect, playback);
    assert.match(rendered.get("bar")!, />Playback<.*>-2 dB</);

    const sendSelect = appear("send-select", "select", send);
    press(down, downSettings);
    assert.deepEqual(commands, [], "incoming selector arrival already blocks old-target writes");
    deck.disappear(playSelect.id);
    await setTimeout(180);
    assert.match(rendered.get("bar")!, />Stream send<.*>-8 dB<.*data-lane="L" data-lit="5".*data-lane="R" data-lit="13"/);
    assert.match(rendered.get(sendSelect.id)!, /<rect width="84" height="84" rx="8" fill="#85efd7"/);
    appear("late-bar", "infobar", { target: "selected" });
    assert.match(rendered.get("late-bar")!, />Stream send<.*>-8 dB</, "a late layout callback does not reopen the transition");
    deck.disappear("late-bar");
    assert.deepEqual(commands, [], "navigation sends no commands");
    press(down, downSettings);
    press(mute, muteSettings);
    assert.deepEqual(commands, [{ op: "adjust", target: send.target, value: -1 }, { op: "toggleMute", target: send.target }]);

    const gameSend = appear("game-send", "select", { target: "send:2" });
    await setTimeout(180);
    press(gameSend, { target: "send:2" });
    deck.disappear(sendSelect.id);
    deck.disappear(gameSend.id);
    press(mute, muteSettings);
    appear("chat-playback", "select", playback);
    appear("game-playback", "select", { target: "virtual:2" });
    await setTimeout(180);
    assert.match(rendered.get("bar")!, />Game<.*>Playback<.*>-4 dB</);
    assert.equal(commands.length, 2);
    press(mute, muteSettings);
    assert.deepEqual(commands.at(-1), { op: "toggleMute", target: "virtual:2" });
});


test("shared lifecycles guard the old target immediately and never restart a held gesture with a late selector", async t => {
    const { deck, appear, press, commands, rendered } = fixture();
    t.after(() => deck.stop());
    const shared = { target: "selected", repeat: true };
    const old = appear("old", "select", { target: "virtual:1" });
    appear("bar", "infobar", { target: "selected" });
    const held = appear("held", "volume", shared);
    const fixed = appear("fixed", "volume", { target: "virtual:2" });
    const otherSelect = appear("other-select", "select", { target: "virtual:2" }, "another-neo");
    const other = appear("other-shared", "volume", { target: "selected" }, "another-neo");
    press(otherSelect, { target: "virtual:2" });
    press(old, { target: "virtual:1" });
    deck.keyDown(held, shared);
    assert.deepEqual(commands, [{ op: "adjust", target: "virtual:1", value: 1 }]);

    // A shared control can be the first incoming callback. The Infobar is kept alive.
    const incoming = appear("incoming-mute", "mute", { target: "selected" });
    deck.keyDown(incoming, { target: "selected" });
    deck.disappear(held.id);
    const reappeared = appear(held.id, "volume", shared);
    press(fixed, { target: "virtual:2" });
    press(other, { target: "selected" });
    await setTimeout(280);
    assert.match(rendered.get("bar")!, />Pick target</, "the outgoing bank must not resume after the quiet period");
    assert.deepEqual(commands, [
        { op: "adjust", target: "virtual:1", value: 1 },
        { op: "adjust", target: "virtual:2", value: 1 },
        { op: "adjust", target: "virtual:2", value: 1 },
    ]);
    deck.disappear(old.id);
    await setTimeout(280);
    assert.match(rendered.get("bar")!, />Pick target</);
    appear("late-send", "select", { target: "send:1" });
    await setTimeout(180);

    assert.match(rendered.get("bar")!, />Stream send<.*>-8 dB</);
    deck.keyDown(reappeared, shared);
    deck.keyDown(incoming, { target: "selected" });
    await setTimeout(35);
    assert.equal(commands.length, 3, "prior holds and blocked presses cannot replay on the new target");
    deck.keyUp(reappeared.id);
    deck.keyUp(incoming.id);
    press(incoming, { target: "selected" });
    assert.deepEqual(commands.at(-1), { op: "toggleMute", target: "send:1" });
});

test("a missing, ambiguous, or unavailable counterpart clears selection and requires a fresh press", { concurrency: true }, async t => {
    await Promise.all(["missing", "ambiguous", "unavailable"].map(reason => t.test(reason, async t => {
        const { deck, appear, press, commands, rendered, targets } = fixture();
        t.after(() => deck.stop());
        const out = appear("play", "select", { target: "virtual:1" });
        appear("bar", "infobar", { target: "selected" });
        const shared = appear("mute", "mute", { target: "selected" });
        press(out, { target: "virtual:1" });
        if (reason === "unavailable") targets.find(target => target.id === "send:1")!.available = false;
        if (reason === "ambiguous") appear("duplicate", "select", { target: "send:1" });
        const nextId = reason === "missing" ? "send:2" : "send:1";
        const next = appear("send", "select", { target: nextId });
        deck.disappear(out.id);
        await setTimeout(1080);
        assert.match(rendered.get("bar")!, />Pick target</);
        press(shared, { target: "selected" });
        assert.deepEqual(commands, []);
        if (reason === "ambiguous") deck.disappear("duplicate");
        if (reason === "unavailable") targets.find(target => target.id === "send:1")!.available = true;
        press(shared, { target: "selected" });
        assert.deepEqual(commands, [], "later availability never restores the discarded selection");
        press(next, { target: nextId });
        press(shared, { target: "selected" });
        assert.deepEqual(commands, [{ op: "toggleMute", target: nextId }]);
    })));
});


test("the first shared Neo control cannot write to the outgoing page", async t => {
    const { deck, appear, press, commands, rendered } = fixture();
    t.after(() => deck.stop());
    const original = appear("old-select", "select", { target: "virtual:1" });
    appear("bar", "infobar", { target: "selected" });
    press(original, { target: "virtual:1" });
    const settings = { target: "selected", mode: "down" };
    const volume = appear("first-shared", "volume", settings);
    press(volume, settings);
    assert.deepEqual(commands, [], "first incoming shared key is guarded even without an outgoing shared key");

    deck.disappear(original.id);
    appear("send-select", "select", { target: "send:1" });
    await setTimeout(180);
    assert.match(rendered.get("bar")!, />Stream send<.*>-8 dB</);
    assert.deepEqual(commands, []);
    press(volume, settings);
    assert.deepEqual(commands, [{ op: "adjust", target: "send:1", value: -1 }]);
});

test("a late duplicate clears automatic selection but respects explicit confirmation", { concurrency: true }, async t => {
    await Promise.all([false, true].map(confirm => t.test(confirm ? "explicit" : "automatic", async t => {
        const { deck, appear, press, commands, rendered } = fixture();
        t.after(() => deck.stop());
        const out = appear("play", "select", { target: "virtual:1" });
        appear("bar", "infobar", { target: "selected" });
        const shared = appear("mute", "mute", { target: "selected" });
        press(out, { target: "virtual:1" });
        deck.disappear(out.id);
        const target = { target: "send:1" };
        const send = appear("send", "select", target);
        await setTimeout(180);
        assert.match(rendered.get("bar")!, />Stream send<.*>-8 dB</);
        if (confirm) press(send, target);

        const duplicate = appear("late-duplicate", "select", target);
        press(shared, { target: "selected" });
        if (confirm) {
            assert.deepEqual(commands, [{ op: "toggleMute", target: "send:1" }]);
            return;
        }
        assert.match(rendered.get("bar")!, />Pick target</);
        assert.deepEqual(commands, []);
        deck.disappear(duplicate.id);
        press(shared, { target: "selected" });
        assert.deepEqual(commands, [], "removing a duplicate does not rearm a discarded selection");
        press(send, target);
        press(shared, { target: "selected" });
        assert.deepEqual(commands, [{ op: "toggleMute", target: "send:1" }]);
    })));
});

test("a same-ID selector survives either order of page lifecycle callbacks", { concurrency: true }, async t => {
    await Promise.all([false, true].map(arrivesFirst => t.test(arrivesFirst ? "arrival first" : "disappearance first", async t => {
        const { deck, appear, press, commands, rendered } = fixture();
        t.after(() => deck.stop());
        const origin = { target: "virtual:1", alias: "Original" };
        const destination = { target: "virtual:1", alias: "Destination" };
        const old = appear("old", "select", origin);
        appear("bar", "infobar", { target: "selected" });
        const shared = appear("mute", "mute", { target: "selected" });
        press(old, origin);
        if (arrivesFirst) appear("same-slot", "select", destination);
        deck.disappear(old.id);
        if (!arrivesFirst) appear("same-slot", "select", destination);

        press(shared, { target: "selected" });
        assert.deepEqual(commands, []);
        await setTimeout(180);
        assert.match(rendered.get("bar")!, />Destination<.*>Playback<.*>-2 dB</);
        assert.match(rendered.get("same-slot")!, /<rect width="84" height="84" rx="8" fill="#85efd7"/);
        press(shared, { target: "selected" });
        assert.deepEqual(commands, [{ op: "toggleMute", target: "virtual:1" }]);
    })));
});


test("an Infobar-first transition still fails closed on late selector evidence or an invalid original target", { concurrency: true }, async t => {
    await Promise.all(["selector evidence", "unavailable target"].map(reason => t.test(reason, async t => {
        const { deck, appear, press, commands, rendered, targets } = fixture();
        t.after(() => deck.stop());
        const original = appear("play", "select", { target: "virtual:1" });
        appear("old-bar", "infobar", { target: "selected" });
        const shared = appear("shared", "mute", { target: "selected" });
        press(original, { target: "virtual:1" });

        deck.infobarAppearing("neo");
        appear("new-bar", "infobar", { target: "selected" });
        deck.disappear("old-bar");
        await setTimeout(270);
        press(shared, { target: "selected" });
        assert.deepEqual(commands, []);

        if (reason === "selector evidence") appear("wrong-slot", "select", { target: "send:2" });
        else targets.find(target => target.id === "virtual:1")!.available = false;
        await setTimeout(815);
        assert.match(rendered.get("new-bar")!, />Pick target</);
        if (reason === "unavailable target") targets.find(target => target.id === "virtual:1")!.available = true;
        press(shared, { target: "selected" });
        assert.deepEqual(commands, [], "the old selection remains disarmed even though the original key is present");
    })));
});
