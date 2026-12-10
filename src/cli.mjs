import { mkdirSync, readFileSync, renameSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { digest, projectRoot, readLiveState } from './lib/windows.mjs';
import { buildFingerprint, generateRegistry } from './lib/reg-generator.mjs';
import { verifyMixer } from './lib/mixer-verify.mjs';

const buildDir = join(projectRoot, 'build');
const output = (value) => console.log(JSON.stringify(value, null, 2));

function writeAtomic(path, bytes) {
  const temp = path + '.' + process.pid + '.tmp';
  writeFileSync(temp, bytes, { flag: 'wx' });
  renameSync(temp, path);
}

function buildPlan(state, profilePath) {
  const input = readFileSync(profilePath);
  const profile = JSON.parse(input.toString('utf8').replace(/^\uFEFF/, ''));
  const { apply, rollback, maxIndex, expects, categories } = generateRegistry(profile, state);
  const manifest = {
    format: 1,
    profilePath,
    profileSha256: digest(input),
    computer: state.computer,
    instanceId: state.instanceId,
    driverPath: state.driverPath,
    driverSha256: state.driverSha256,
    physicalMaxSd: maxIndex,
    stockEndpoints: {
      playback: state.endpoints.filter(row => row.side === 'playback').length,
      recording: state.endpoints.filter(row => row.side === 'recording').length,
    },
    expectedVirtualEndpoints: expects,
    mediaCategories: categories,
    liveFingerprint: buildFingerprint(state),
    files: { 'apply.reg': digest(apply), 'rollback.reg': digest(rollback) },
  };
  return { manifest, apply, rollback };
}

function main(args) {
  if (args.length === 1 && args[0] === 'status') {
    const { shape, mediaCategoryKeys, ...live } = readLiveState();
    output({ ...live, virtualProfiles: shape.filter(row => /VirtualChannelProfiles|^Plugin/i.test(row.path)) });
    return;
  }
  if (args.length === 3 && args[0] === 'verify-mixer' && args[1] === '--mixer') {
    output(verifyMixer(args[2], readLiveState()));
    return;
  }
  if (args.length === 3 && args[0] === 'build' && args[1] === '--profile') {
    const plan = buildPlan(readLiveState(), resolve(args[2]));
    mkdirSync(buildDir, { recursive: true });
    writeAtomic(join(buildDir, 'apply.reg'), plan.apply);
    writeAtomic(join(buildDir, 'rollback.reg'), plan.rollback);
    writeAtomic(join(buildDir, 'manifest.json'), JSON.stringify(plan.manifest, null, 2) + '\n');
    output(plan.manifest);
    return;
  }
  if (args.length === 2 && args[0] === 'build' && args[1] === '--check') {
    const stored = JSON.parse(readFileSync(join(buildDir, 'manifest.json'), 'utf8'));
    const plan = buildPlan(readLiveState(), stored.profilePath);
    if (JSON.stringify(stored) !== JSON.stringify(plan.manifest) ||
        !readFileSync(join(buildDir, 'apply.reg')).equals(plan.apply) ||
        !readFileSync(join(buildDir, 'rollback.reg')).equals(plan.rollback)) {
      throw new Error('Build files or the live baseline have changed. Rebuild and review the new files.');
    }
    output(plan.manifest);
    return;
  }
  throw new Error('Usage: node src/cli.mjs status | verify-mixer --mixer <path> | build --profile <path>');
}

try {
  main(process.argv.slice(2));
} catch (error) {
  console.error(error.message);
  process.exitCode = 1;
}
