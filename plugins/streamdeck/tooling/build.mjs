import { build } from "esbuild";
import { readFile, writeFile, copyFile } from "node:fs/promises";
import { fileURLToPath } from "node:url";

const here = new URL("../", import.meta.url);
const plugin = new URL("com.sekkamoyou.topping-enhanced.sdPlugin/", here);
const [pkg, lock, manifest] = await Promise.all([
    new URL("package.json", here),
    new URL("package-lock.json", here),
    new URL("manifest.json", plugin),
].map(async file => JSON.parse(await readFile(file, "utf8"))));
const manifestVersion = /^(\d+\.\d+\.\d+)\.\d+$/.exec(manifest.Version)?.[1];
if (!manifestVersion || pkg.version !== manifestVersion || lock.version !== pkg.version || lock.packages?.[""]?.version !== pkg.version) {
    throw new Error("Match the npm package and lockfile versions to the first three fields of the Stream Deck manifest version.");
}

const bin = new URL("bin/", plugin);
const result = await build({
    absWorkingDir: fileURLToPath(here),
    entryPoints: ["src/plugin.ts"],
    outfile: fileURLToPath(new URL("plugin.js", bin)),
    bundle: true,
    platform: "node",
    target: "node24",
    format: "cjs",
    metafile: true,
});

const licenses = new Set();
for (const input of Object.keys(result.metafile.inputs)) {
    const match = /^node_modules\/((?:@[^/]+\/)?[^/]+)\//.exec(input);
    if (match) licenses.add(match[1]);
}
const notices = await Promise.all([...licenses].sort().map(async name => {
    const license = await readFile(new URL("node_modules/" + name + "/LICENSE", here), "utf8");
    return name + "\n\n" + license.trimEnd();
}));
await writeFile(new URL("THIRD-PARTY-NOTICES.txt", bin), notices.join("\n\n---\n\n") + "\n");
await copyFile(new URL("../../LICENSE", here), new URL("LICENSE", bin));
