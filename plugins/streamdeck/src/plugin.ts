import streamDeck from "@elgato/streamdeck";
import { registerActions, settle } from "./adapter.ts";
import { DeckController } from "./deck.ts";
import { MixerPipe } from "./pipe.ts";

async function main(): Promise<void> {
    const mixer = new MixerPipe();
    const language = /^ko(?:-|$)/i.test(streamDeck.info.application.language) ? "ko" : "en";
    const deck = new DeckController(mixer, language, (context, payload) => {
        if (streamDeck.ui.action?.id === context) settle(streamDeck.ui.sendToPropertyInspector(payload));
    });
    registerActions(streamDeck, deck);
    await streamDeck.connect();
    mixer.start();
    process.once("beforeExit", () => { deck.stop(); mixer.stop(); });
}

void main().catch(() => { process.exitCode = 1; });
