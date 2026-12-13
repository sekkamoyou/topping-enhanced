"use strict";

(() => {
    const prefix = "com.sekkamoyou.topping-enhanced.";
    const modes = {
        volume: [["up", "up"], ["down", "down"], ["set", "set"]],
        mute: [["toggle", "toggleMute"], ["on", "muteOn"], ["off", "muteOff"]],
        select: [],
        meter: [],
        gate: [["toggle", "toggleGate"], ["on", "gateOn"], ["off", "gateOff"]],
        window: [["show", "show"], ["hide", "hide"]],
        infobar: []
    };
    const appearanceChoices = {
        displayMode: [["auto", "layoutAuto"], ["compact", "layoutCompact"], ["detail", "layoutDetail"]],
        icon: [
            ["auto", "iconAuto"], ["mic", "iconMic"], ["chat", "iconChat"], ["game", "iconGame"],
            ["music", "iconMusic"], ["browser", "iconBrowser"], ["system", "iconSystem"],
            ["speaker", "iconSpeaker"], ["broadcast", "iconBroadcast"], ["dac", "iconDac"],
            ["channel", "iconChannel"]
        ]
    };
    const form = document.getElementById("settings");
    const fieldset = form.querySelector("fieldset");
    const fields = form.elements;
    const status = document.getElementById("status");
    const targetNote = document.getElementById("target-note");
    const numberError = document.getElementById("number-error");
    const numberFields = ["value", "step", "pressedStep", "resetDb"];
    const checkboxDefaults = { showName: true, showDb: true, meter: true, repeat: false };
    const settingsRequest = "initial-settings";

    function numbered(kind, length, text) {
        return Array.from({ length }, (_, index) =>
            [`${kind}:${index}`, text, index + 1]);
    }

    function withSides(pairs) {
        return pairs.flatMap(([id, text, number]) => [
            [id, text, number],
            [`${id}:l`, text, number, "L"],
            [`${id}:r`, text, number, "R"]
        ]);
    }

    const groups = [
        ["virtual", numbered("virtual", 12, "virtualName")],
        ["loopback", numbered("loopback", 12, "loopbackName")],
        ["streamMix", [["stream", "stream"], ...numbered("send", 12, "sendName")]],
        ["buses", numbered("bus", 4, "busName")],
        ["inputs", [["input:0", "analog1"], ["input:1", "analog2"], ["input:2", "mobileIn"]]],
        ["outputs", withSides([["output:0", "main"], ["output:1", "mobileOut"], ["output:2", "optical"]])],
        ["hwloop", withSides(numbered("hwloop", 3, "hwloopName"))],
        ["gates", [["gate:headphones", "headphones"], ["gate:trs", "trs"], ["gate:aux", "aux"]]]
    ];
    const targetIds = new Set(groups.flatMap(([, targets]) => targets.map(([id]) => id)));

    let active;
    let language = "en";

    function t(key) {
        return inspectorStrings[language][key];
    }

    function visible(id, show) {
        document.getElementById(id).hidden = !show;
    }

    function translatePage(locale) {
        language = String(locale).toLowerCase().split(/[-_]/)[0] === "ko" ? "ko" : "en";
        document.documentElement.lang = language;
        document.querySelectorAll("[data-text]").forEach(element => {
            element.textContent = t(element.dataset.text);
        });
    }

    function object(value) {
        return value !== null && typeof value === "object" && !Array.isArray(value);
    }

    function parse(text) {
        if (typeof text !== "string" || text.length > 262144) return undefined;
        try {
            const value = JSON.parse(text);
            return object(value) ? value : undefined;
        } catch {
            return undefined;
        }
    }

    function setStatus(session) {
        let text = "waitingHost";
        let tone = "waiting";
        if (session?.closed) {
            text = "disconnected";
            tone = "offline";
        } else if (session?.ready) {
            if (session.online) {
                text = session.locked ? "locked" : "online";
                tone = session.locked ? "locked" : "ready";
            } else if (session.online === false) {
                text = "offline";
                tone = "offline";
            } else {
                text = "waitingMixer";
            }
        }
        const label = t(text);
        if (status.textContent !== label) status.textContent = label;
        status.parentElement.dataset.tone = tone;
        visible("offline-help", text === "offline");
    }

    function option(value, label, disabled = false) {
        const element = document.createElement("option");
        element.value = value;
        element.textContent = label;
        element.disabled = disabled;
        return element;
    }

    function allowsTarget(kind, id) {
        if (id === "selected") return kind !== "select" && kind !== "window";
        if (!targetIds.has(id) || kind === "window") return false;
        if (kind === "select") return true;
        return id.startsWith("gate:") === (kind === "gate");
    }

    function targetName(entry, name) {
        const [, key, number, side] = entry;
        const fallback = t(key).replace("{n}", number)
            .replace("{pair}", `${number * 2 - 1}/${number * 2}`);
        if (!side) return name || fallback;
        // Display the side when the mixer supplies the same name for both channels.
        const suffix = side === "L" ? /(?:\bL\b|\bLeft\b|왼쪽)\)?$/i : /(?:\bR\b|\bRight\b|오른쪽)\)?$/i;
        return name && suffix.test(name) ? name : `${name || fallback} · ${side}`;
    }

    function targetOptions(session, binding) {
        return groups.map(([label, entries]) => [t(label), entries.flatMap(entry => {
            const [id, , , side] = entry;
            if (!allowsTarget(session.kind, id)) return [];
            const target = session.targets.get(id);
            const available = target?.available === true;
            if (binding !== id && (session.online && !target || side && !(session.online && available))) return [];
            const name = session.online ? target?.name || session.names.get(id) : session.names.get(id);
            const unavailable = session.online === true && !available;
            const display = targetName(entry, name);
            return [[id, unavailable ? `${display} · ${t("unavailable")}` : display, unavailable]];
        })]).filter(([, entries]) => entries.length);
    }

    function renderTargets(session) {
        if (session.kind === "window" || document.hidden) return;

        const canShare = allowsTarget(session.kind, "selected");
        const binding = typeof session.settings.target === "string"
            ? session.settings.target : canShare ? "selected" : "";
        const grouped = targetOptions(session, binding);
        const found = binding === "selected" && canShare || grouped.some(([, entries]) =>
            entries.some(([id]) => id === binding));
        const orphaned = !!binding && !found;
        const view = JSON.stringify([binding, grouped, canShare, orphaned]);
        if (session.targetView !== view) {
            session.targetView = view;
            const list = fields.namedItem("target");
            const children = [option("", t("chooseTarget"), true)];
            if (canShare) children.push(option("selected", t("selected")));
            if (orphaned) {
                children.push(option(binding, `${t("savedTarget")} · ${binding.slice(0, 120)}`, true));
            }
            for (const [label, entries] of grouped) {
                const group = document.createElement("optgroup");
                group.label = label;
                group.append(...entries.map(([id, name, disabled]) => option(id, name, disabled)));
                children.push(group);
            }
            list.replaceChildren(...children);
            list.value = binding;
        }

        let note = "";
        const target = session.targets.get(binding);
        if (binding === "selected" && canShare) note = t("selectedHelp");
        else if (orphaned || session.online && binding && !target?.available) note = t("unavailableHelp");
        else if (session.online && target?.writable === false &&
            ["volume", "mute", "gate"].includes(session.kind)) note = t("readOnly");
        if (targetNote.textContent !== note) targetNote.textContent = note;
        targetNote.hidden = !note;
    }

    function modeFor(session) {
        const choices = modes[session.kind];
        return choices.some(([value]) => value === session.settings.mode)
            ? session.settings.mode : choices[0]?.[0];
    }

    function appearanceValue(name, settings) {
        return appearanceChoices[name].some(([value]) => value === settings[name]) ? settings[name] : "auto";
    }

    // These are action-setting limits. The mixer can narrow the effective dB range per target.
    function numberRange(name, mode) {
        if (name === "value") return mode === "set" ? [-120, 24] : [1, 60];
        if (name === "resetDb") return [-120, 24];
        return [1, 24];
    }

    function validNumber(value, min, max) {
        return Number.isInteger(value) && value >= min && value <= max;
    }

    function renderFields(session) {
        if (document.hidden) return;
        const { kind, encoder, settings } = session;
        const dial = kind === "volume" && encoder;
        const keyVolume = kind === "volume" && !dial;
        const keypad = !dial && kind !== "infobar";
        const layout = keypad ? appearanceValue("displayMode", settings) : "auto";
        const compact = layout === "compact";
        const hasLevel = kind !== "window" && kind !== "gate";
        const showName = kind !== "window" && (!compact || kind === "select" || kind === "meter");
        const showDb = hasLevel && (!compact || kind === "select");
        const showMeter = hasLevel && (!compact || kind === "meter");
        const mode = modeFor(session);
        const showMode = modes[kind].length > 0 && !dial;
        visible("mode-row", showMode);
        visible("behavior-group", showMode || dial);
        visible("value-row", keyVolume);
        visible("encoder-rows", dial);
        visible("repeat-row", keyVolume && mode !== "set");
        visible("target-group", kind !== "window");
        visible("display-group", keypad || showName || showDb || showMeter);
        visible("key-display", keypad);
        visible("auto-layout-note", keypad && layout === "auto");
        visible("select-appearance", kind === "select");
        visible("show-name-row", showName);
        visible("show-db-row", showDb);
        visible("meter-row", showMeter);

        const modeField = fields.namedItem("mode");
        modeField.value = mode ?? "";
        document.getElementById("value-label").textContent = t(mode === "set" ? "setDb" : "amount");
        fields.namedItem("displayMode").value = layout;
        fields.namedItem("icon").value = appearanceValue("icon", settings);
        fields.namedItem("alias").value = typeof settings.alias === "string" ? settings.alias : "";

        const defaults = { value: mode === "set" ? 0 : 1, step: 1, pressedStep: 5, resetDb: 0 };
        for (const name of numberFields) {
            const field = fields.namedItem(name);
            const [min, max] = numberRange(name, mode);
            field.min = String(min);
            field.max = String(max);
            field.value = validNumber(settings[name], min, max) ? settings[name] : defaults[name];
            field.removeAttribute("aria-invalid");
        }
        numberError.hidden = true;
        for (const [name, fallback] of Object.entries(checkboxDefaults)) {
            fields.namedItem(name).checked = typeof settings[name] === "boolean" ? settings[name] : fallback;
        }
    }

    function send(session, event, payload) {
        if (!session.ready || session.socket.readyState !== WebSocket.OPEN) return false;
        // Stream Deck routes outbound PI commands by the registered inspector UUID.
        const message = { event, context: session.uuid, action: session.action, payload };
        if (event === "getSettings") message.id = settingsRequest;
        session.socket.send(JSON.stringify(message));
        return true;
    }

    function requestTargets(session) {
        if (!document.hidden) send(session, "sendToPlugin", { event: "getTargets" });
    }

    function receiveTargets(session, payload) {
        if (payload?.event !== "targets" || typeof payload.online !== "boolean" ||
            typeof payload.locked !== "boolean" || !Array.isArray(payload.targets)) return;
        session.online = payload.online;
        session.locked = payload.locked;
        session.targets.clear();
        for (const item of payload.targets) {
            if (!targetIds.has(item?.id) || session.targets.has(item.id)) continue;
            const name = typeof item.name === "string" ? item.name.trim().slice(0, 256) : "";
            session.targets.set(item.id, { name, available: item.available === true, writable: item.writable === true });
            if (name) session.names.set(item.id, name);
        }
        if (!document.hidden) {
            setStatus(session);
            renderTargets(session);
        }
    }

    function receiveSettings(session, message) {
        const { payload } = message;
        if (!object(payload?.settings)) return;
        const isInitial = message.id === settingsRequest || session.awaitingSettings && !message.id;
        if (isInitial) {
            session.awaitingSettings = false;
            if (session.edited) return;
        }
        session.settings = { ...payload.settings };
        if (payload.controller === "Encoder" || payload.controller === "Keypad") {
            session.encoder = payload.controller === "Encoder";
        }
        renderFields(session);
        renderTargets(session);
    }

    function validateNumber(field) {
        const valid = validNumber(field.valueAsNumber, Number(field.min), Number(field.max));
        if (valid) field.removeAttribute("aria-invalid");
        else field.setAttribute("aria-invalid", "true");
        const invalid = form.querySelector('input[aria-invalid="true"]');
        if (invalid) {
            numberError.textContent = t("integerRange").replace("{min}", invalid.min).replace("{max}", invalid.max);
        }
        numberError.hidden = !invalid;
        return valid;
    }

    function save(session, patch) {
        if (Object.keys(patch).every(key => patch[key] === session.settings[key])) return false;
        const settings = { ...session.settings, ...patch };
        if (!send(session, "setSettings", settings)) return false;
        session.settings = settings;
        session.edited = true;
        return true;
    }

    form.addEventListener("submit", event => event.preventDefault());
    form.addEventListener("input", event => {
        if (numberFields.includes(event.target.name)) validateNumber(event.target);
    });
    form.addEventListener("change", event => {
        const session = active;
        const field = event.target;
        if (!session?.ready || document.hidden || field.closest("[hidden]")) return;
        const name = field.name;
        if (name === "target") {
            if (!allowsTarget(session.kind, field.value)) return;
            if (session.online && field.value !== "selected" && !session.targets.get(field.value)?.available) return;
            if (save(session, { target: field.value })) renderTargets(session);
        } else if (name === "mode") {
            if (!modes[session.kind].some(([value]) => value === field.value)) return;
            const patch = { mode: field.value };
            if (session.kind === "volume" && (modeFor(session) === "set") !== (field.value === "set")) {
                patch.value = field.value === "set" ? 0 : 1;
            }
            if (save(session, patch)) renderFields(session);
        } else if (numberFields.includes(name)) {
            if (validateNumber(field)) save(session, { [name]: field.valueAsNumber });
        } else if (Object.hasOwn(appearanceChoices, name)) {
            if (!appearanceChoices[name].some(([value]) => value === field.value)) return;
            if (save(session, { [name]: field.value }) && name === "displayMode") renderFields(session);
        } else if (name === "alias") {
            const clean = field.value.replace(/[\x00-\x1f\x7f]/g, " ").trim();
            const alias = Array.from(clean).slice(0, field.maxLength).join("");
            field.value = alias;
            save(session, { alias: alias || undefined });
        } else if (Object.hasOwn(checkboxDefaults, name)) {
            save(session, { [name]: field.checked });
        }
    });

    document.addEventListener("visibilitychange", () => {
        if (document.hidden || !active) return;
        setStatus(active);
        renderFields(active);
        renderTargets(active);
        requestTargets(active);
    });
    window.addEventListener("pagehide", () => active?.socket.close());

    // Stream Deck invokes this callback for the selected key, encoder or Infobar.
    window.connectElgatoStreamDeckSocket = (port, uuid, registerEvent, infoJson, actionJson) => {
        const actionInfo = parse(actionJson);
        const action = actionInfo?.action;
        const context = actionInfo?.context;
        const kind = typeof action === "string" && action.startsWith(prefix) ? action.slice(prefix.length) : "";
        const socketPort = Number(port);
        if (!Number.isInteger(socketPort) || socketPort < 1 || socketPort > 65535 ||
            !Object.hasOwn(modes, kind) || typeof context !== "string" || !context ||
            typeof uuid !== "string" || !uuid || registerEvent !== "registerPropertyInspector") return;

        const previous = active;
        const socket = new WebSocket(`ws://127.0.0.1:${socketPort}`);
        const initial = actionInfo.payload;
        const session = {
            socket, uuid, action, context, kind, encoder: initial?.controller === "Encoder",
            settings: object(initial?.settings) ? { ...initial.settings } : {},
            targets: new Map(), names: new Map()
        };
        active = session;
        previous?.socket.close();

        translatePage(parse(infoJson)?.application?.language ?? navigator.language);
        for (const [name, choices] of Object.entries({ mode: modes[kind], ...appearanceChoices })) {
            fields.namedItem(name).replaceChildren(...choices.map(([value, key]) => option(value, t(key))));
        }
        fields.namedItem("alias").placeholder = t("targetNamePlaceholder");
        document.getElementById("action-title").textContent = t(kind === "meter" ? "meterAction" : kind);
        const icon = document.getElementById("action-icon");
        icon.src = `../imgs/${kind}.png`;
        icon.srcset = `../imgs/${kind}@2x.png 2x`;
        icon.hidden = false;
        form.hidden = false;
        fieldset.disabled = true;
        setStatus(session);
        renderFields(session);
        renderTargets(session);

        socket.onopen = () => {
            if (active !== session || session.closed) return;
            socket.send(JSON.stringify({ event: registerEvent, uuid }));
            session.ready = true;
            session.awaitingSettings = true;
            send(session, "getSettings");
            requestTargets(session);
            fieldset.disabled = false;
            if (!document.hidden) setStatus(session);
        };
        socket.onmessage = event => {
            if (active !== session || !session.ready) return;
            const message = parse(event.data);
            if (!message || (message.context !== session.context && message.context !== session.uuid) ||
                (message.action !== undefined && message.action !== action)) return;
            if (message.event === "sendToPropertyInspector") receiveTargets(session, message.payload);
            else if (message.event === "didReceiveSettings") receiveSettings(session, message);
        };
        socket.onerror = socket.onclose = () => {
            if (active !== session) return;
            session.ready = false;
            session.closed = true;
            session.online = undefined;
            session.targets.clear();
            fieldset.disabled = true;
            if (!document.hidden) {
                setStatus(session);
                renderTargets(session);
            }
        };
    };
})();
