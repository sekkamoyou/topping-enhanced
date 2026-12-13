import assert from "node:assert/strict";
import { Duplex, PassThrough } from "node:stream";
import { test } from "node:test";
import { setImmediate, setTimeout } from "node:timers/promises";
import { MixerPipe } from "../src/pipe.ts";
import { DeckController } from "../src/deck.ts";
import { isTargetId, readState, validRequest } from "../src/protocol.ts";

function connection() {
    const receive = new PassThrough();
    const send = new PassThrough();
    const socket = Duplex.from({ readable: receive, writable: send });
    let sent = "";
    send.setEncoding("utf8").on("data", chunk => { sent += chunk; });
    return {
        socket,
        receive,
        write: (frame: unknown) => receive.write(JSON.stringify(frame) + "\n"),
        get sent() { return sent; },
    };
}

const slot = { id: "virtual:0", name: "음악", available: true, writable: true, db: -3, muted: false,
    off: false, minDb: -60, maxDb: 12, peak: null };
const state = { v: 1, type: "state", online: true, locked: false, targets: [slot] };
async function until(predicate: () => boolean): Promise<void> {
    for (let attempts = 0; attempts < 100; attempts++) {
        if (predicate()) return;
        await setTimeout(10);
    }
    assert.fail("Mock transport did not reach the expected state");
}

test("pipe waits for state, reads fragmented UTF-8, and completes requests by id", async t => {
    const mock = connection();
    const pipe = new MixerPipe(() => mock.socket);
    t.after(() => pipe.stop());
    pipe.start();
    const adjust = { op: "adjust", target: "virtual:0", value: -1 } as const;
    assert.deepEqual(await pipe.request(adjust), { ok: false, error: "offline" });
    const data = Buffer.from(JSON.stringify(state) + "\n");
    const split = data.indexOf(Buffer.from("음")) + 1;
    mock.receive.write(data.subarray(0, split));
    mock.receive.write(data.subarray(split));
    await until(() => pipe.state !== null);
    assert.equal(pipe.state?.targets[0]?.name, "음악");
    assert.equal(pipe.state?.targets[0]?.peak, null);

    const request = pipe.request(adjust);
    await until(() => mock.sent.endsWith("\n"));
    const { id, ...body } = JSON.parse(mock.sent);
    assert.deepEqual(body, { v: 1, ...adjust });
    mock.write({ v: 1, type: "result", id: "foreign", ok: true });
    mock.write({ v: 1, type: "result", id, ok: false, error: "locked" });
    assert.deepEqual(await request, { ok: false, error: "locked" });
    assert.equal(pipe.state?.targets[0]?.db, -3);
});

test("the thirty-third command alerts, stays out of the pipe, and does not repeat after capacity frees", async t => {
    const mock = connection();
    const pipe = new MixerPipe(() => mock.socket);
    const deck = new DeckController(pipe, "en", () => {}, 5, 5);
    t.after(() => { deck.stop(); pipe.stop(); });
    pipe.start();
    mock.write(state);
    await until(() => pipe.state !== null);

    const pending = Array.from({ length: 32 }, () => pipe.request({ op: "adjust", target: "virtual:0", value: 1 }));
    const settings = { target: "virtual:0", repeat: true };
    let alerts = 0;
    const view = { id: "full", device: "deck", kind: "volume", dial: false,
        alert() { alerts++; }, image() {}, feedback() {} } as const;
    deck.appear(view, settings);
    deck.keyDown(view, settings);
    await setImmediate();
    assert.equal(alerts, 1);
    const frames = mock.sent.trim().split("\n").map(line => JSON.parse(line));
    assert.equal(frames.length, 32);
    for (const { id } of frames) mock.write({ v: 1, type: "result", id, ok: true });
    assert.ok((await Promise.all(pending)).every(result => result.ok));
    await setTimeout(25);
    assert.equal(mock.sent.trim().split("\n").length, 32);
    assert.equal(alerts, 1);
});

test("disconnect discards in-flight commands and reconnect sends no replay", async t => {
    const first = connection();
    const second = connection();
    let opens = 0;
    const pipe = new MixerPipe(() => (opens++ === 0 ? first : second).socket, 5);
    t.after(() => pipe.stop());
    pipe.start();
    first.write(state);
    await until(() => pipe.state !== null);
    const pending = pipe.request({ op: "mute", target: "virtual:0", value: true });
    first.socket.destroy();
    assert.deepEqual(await pending, { ok: false, error: "offline" });
    await until(() => opens === 2);
    assert.equal(pipe.state, null);
    second.write(state);
    await until(() => pipe.state !== null);
    await setImmediate();
    assert.equal(second.sent, "");
});

test("a missing heartbeat or invalid snapshot clears authoritative state", async t => {
    const expiring = connection();
    const malformed = connection();
    const pipe = new MixerPipe(() => expiring.socket, 10000, 100);
    const other = new MixerPipe(() => malformed.socket, 10000);
    t.after(() => { pipe.stop(); other.stop(); });
    pipe.start();
    expiring.write(state);
    await until(() => pipe.state !== null);
    await until(() => pipe.state === null);
    assert.equal(expiring.socket.destroyed, true);

    other.start();
    malformed.write(state);
    await until(() => other.state !== null);
    malformed.write({ ...state, targets: [slot, slot] });
    await until(() => other.state === null);
    assert.equal(malformed.socket.destroyed, true);
});

test("target validation accepts side IDs and rejects nonsensical commands", () => {
    for (const id of ["output:0:l", "output:2:r", "hwloop:2:l", "hwloop:2:r", "send:11", "loopback:0", "gate:aux"])
        assert.equal(isTargetId(id), true, id);
    for (const id of ["output:3:l", "hwloop:2:center", "virtual:0:l", "virtual:12", "input:0:r", "output:0:l\n"])
        assert.equal(isTargetId(id), false, id);
    assert.equal(readState({ ...state, targets: [{ ...slot, minDb: 10, maxDb: 1 }] }), null);
    const stereo = readState({ ...state, targets: [{ ...slot, peak: -7, peakL: -7, peakR: null }] });
    assert.equal(stereo?.targets[0]?.peakL, -7);
    assert.equal(stereo?.targets[0]?.peakR, null);
    assert.equal(readState({ ...state, targets: [{ ...slot, peakR: "not a reading" }] }), null);
    assert.equal(validRequest({ op: "set", target: "virtual:0", value: 1.5 }), false);
    assert.equal(validRequest({ op: "adjust", target: "gate:trs", value: 1 }), false);
    assert.equal(validRequest({ op: "adjust", target: "stream", value: 0 }), false);
    assert.equal(validRequest({ op: "set", target: "bus:0", value: -121 }), false);
    assert.equal(validRequest({ op: "mute", target: "output:0:r", value: true }), true);
    assert.equal(validRequest({ op: "gate", target: "gate:trs", value: false }), true);
});
