import { createConnection } from "node:net";
import type { Duplex } from "node:stream";
import { PIPE_PATH, readState, record, validRequest } from "./protocol.ts";
import type { MixerState, Request, Result } from "./protocol.ts";

export interface MixerConnection {
    readonly state: MixerState | null;
    request(request: Request): Promise<Result>;
    subscribe(fn: (state: MixerState | null) => void): () => void;
}

const MAX_LINE_BYTES = 64 * 1024;
const MAX_IN_FLIGHT = 32;
type Pending = { resolve: (value: Result) => void; timeout: NodeJS.Timeout };

export class MixerPipe implements MixerConnection {
    private socket: Duplex | undefined;
    private reconnect: NodeJS.Timeout | undefined;
    private heartbeat: NodeJS.Timeout | undefined;
    private pending = new Map<string, Pending>();
    private listeners = new Set<(state: MixerState | null) => void>();
    private sequence = 0;
    private running = false;
    private current: MixerState | null = null;

    private readonly open: () => Duplex;
    private readonly retryMs: number;
    private readonly heartbeatMs: number;
    private readonly timeoutMs: number;

    constructor(open: () => Duplex = () => createConnection(PIPE_PATH), retryMs = 750, heartbeatMs = 6500, timeoutMs = 4000) {
        this.open = open;
        this.retryMs = retryMs;
        this.heartbeatMs = heartbeatMs;
        this.timeoutMs = timeoutMs;
    }

    get state(): MixerState | null { return this.current; }

    subscribe(fn: (state: MixerState | null) => void): () => void {
        this.listeners.add(fn);
        return () => { this.listeners.delete(fn); };
    }

    start(): void {
        if (this.running) return;
        this.running = true;
        this.connect();
    }

    stop(): void {
        this.running = false;
        clearTimeout(this.reconnect);
        this.detach();
    }

    request(request: Request): Promise<Result> {
        if (!validRequest(request)) return Promise.resolve({ ok: false, error: "invalidRequest" });
        const socket = this.socket;
        if (!socket || !this.current || socket.destroyed) return Promise.resolve({ ok: false, error: "offline" });
        if (request.target !== undefined) {
            const target = this.current.targets.find(row => row.id === request.target);
            if (!this.current.online || !target?.available || !target.writable)
                return Promise.resolve({ ok: false, error: "unavailable" });
        }
        if (this.pending.size >= MAX_IN_FLIGHT || socket.writableNeedDrain)
            return Promise.resolve({ ok: false, error: "busy" });

        const id = (++this.sequence).toString(36);
        return new Promise(resolve => {
            const timeout = setTimeout(() => {
                this.pending.delete(id);
                resolve({ ok: false, error: "timeout" });
            }, this.timeoutMs).unref();
            this.pending.set(id, { resolve, timeout });
            try {
                socket.write(JSON.stringify({ v: 1, id, ...request }) + "\n");
            } catch {
                this.detach();
            }
        });
    }

    private connect(): void {
        if (!this.running) return;
        let socket: Duplex;
        try { socket = this.open(); }
        catch { this.schedule(); return; }

        this.socket = socket;
        let incoming = "";
        socket.setEncoding("utf8");
        socket.on("data", (chunk: string) => {
            if (this.socket !== socket) return;
            incoming += chunk;
            for (let end = incoming.indexOf("\n"); end !== -1; end = incoming.indexOf("\n")) {
                const line = incoming.slice(0, end);
                incoming = incoming.slice(end + 1);
                if (Buffer.byteLength(line) > MAX_LINE_BYTES || !this.readLine(line, socket)) {
                    this.detach();
                    return;
                }
            }
            if (Buffer.byteLength(incoming) > MAX_LINE_BYTES) this.detach();
        });
        const lost = () => {
            if (this.socket === socket) this.detach();
        };
        socket.on("error", lost);
        socket.once("end", lost);
        socket.once("close", lost);
        this.kickHeartbeat(socket);
    }

    private readLine(line: string, socket: Duplex): boolean {
        let value: unknown;
        try { value = JSON.parse(line); }
        catch { return false; }
        if (!record(value) || value.v !== 1) return false;
        if (value.type === "state") {
            const state = readState(value);
            if (!state) return false;
            this.kickHeartbeat(socket);
            this.update(state);
            return true;
        }
        if (value.type !== "result" || typeof value.id !== "string" || typeof value.ok !== "boolean") return false;

        const pending = this.pending.get(value.id);
        if (pending) {
            clearTimeout(pending.timeout);
            this.pending.delete(value.id);
            pending.resolve(value.ok ? { ok: true } : {
                ok: false,
                error: typeof value.error === "string" ? value.error.slice(0, 64) : "rejected",
            });
        }
        return true;
    }

    private update(state: MixerState | null): void {
        this.current = state;
        for (const fn of this.listeners) fn(state);
    }

    private kickHeartbeat(socket: Duplex): void {
        clearTimeout(this.heartbeat);
        this.heartbeat = setTimeout(() => {
            if (this.socket === socket) this.detach();
        }, this.heartbeatMs).unref();
    }

    private detach(): void {
        clearTimeout(this.heartbeat);
        const socket = this.socket;
        this.socket = undefined;
        socket?.destroy();
        for (const pending of this.pending.values()) {
            clearTimeout(pending.timeout);
            pending.resolve({ ok: false, error: "offline" });
        }
        this.pending.clear();
        if (this.current) this.update(null);
        this.schedule();
    }

    private schedule(): void {
        clearTimeout(this.reconnect);
        if (this.running) this.reconnect = setTimeout(() => this.connect(), this.retryMs).unref();
    }
}
