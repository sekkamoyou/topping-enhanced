import test from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { dbToQ824, generateRegistry, weightBinary } from '../src/lib/reg-generator.mjs';
import { verifyMixer } from '../src/lib/mixer-verify.mjs';
import { projectRoot, readLiveState } from '../src/lib/windows.mjs';

const profile = JSON.parse(readFileSync(join(projectRoot, 'profiles/e2x2-otg-6pair.json'), 'utf8'));
const instanceId = 'USB\\VID_152A&PID_8756\\7&SYNTHETIC&0&1';
function stock() {
  return {
    instanceId, upperFilters: [], mediaCategoryKeys: [],
    shape: [
      'Config', 'Config\\SoundDeviceProfiles', 'Config\\SoundDeviceProfiles\\plb', 'Config\\SoundDeviceProfiles\\rec',
      'Config\\StreamFormatIn_01', 'Config\\StreamFormatOut_01', 'Config\\StreamFormatOut_02',
    ].map(path => ({ path, valueNames: [] })),
    physical: {
      plb: [{ key: 'sd1', name: 'Playback 1/2', locations: [{ index: 0 }, { index: 1 }] }, { key: 'sd4', locations: [] }],
      rec: [{ key: 'sd5', locations: [] }],
    },
  };
}

function parseReg(bytes) {
  assert.equal(bytes.subarray(0, 2).toString('hex'), 'fffe');
  const lines = bytes.toString('utf16le').split('\r\n');
  assert.equal(lines.shift(), '\ufeffWindows Registry Editor Version 5.00');
  let node;
  const keys = new Map();
  const deleted = [];
  for (const line of lines) {
    if (!line) continue;
    if (line.startsWith('[-')) {
      deleted.push(line.slice(2, -1));
    } else if (line.startsWith('[')) {
      node = [];
      keys.set(line.slice(1, -1), node);
    } else {
      node.push(line);
    }
  }
  return { keys, deleted };
}

test('registry encodes twelve contiguous virtual channels and appends twelve sound devices', () => {
  const built = generateRegistry(profile, stock());
  assert.deepEqual(built.maxIndex, { plb: 4, rec: 5 });
  assert.equal(built.expects.length, 12);
  const { keys } = parseReg(built.apply);
  const root = 'HKEY_LOCAL_MACHINE\\SYSTEM\\CurrentControlSet\\Enum\\' + instanceId + '\\Device Parameters\\';
  for (const [side, start, direction, label] of [['plb', 5, 'out', 'Out'], ['rec', 6, 'in', 'In']]) {
    for (let pair = 0; pair < 6; pair++) {
      const endpoint = root + 'Config\\SoundDeviceProfiles\\' + side + '\\sd' + (start + pair);
      assert.equal(keys.get(endpoint).length, 4);
      const name = "Virt " + label + " " + (2 * pair + 1) + "/" + (2 * pair + 2);
      assert.ok(keys.get(endpoint).includes('"DisplayName"="' + name + '"'));
      assert.ok([...keys.values()].some(values => values.includes('"Name"="' + name + '"')));
      for (const index of [0, 1]) {
        const n = (2 * pair + index).toString(16).padStart(8, '0');
        assert.deepEqual(keys.get(endpoint + '\\Loc_0' + index), ['"ChannelIndex"=dword:' + n, '"Virtual"=dword:00000001']);
        const channel = root + 'Config\\VirtualChannelProfiles\\te_e2x2_vc_' + direction + '\\Vchan_' + String(2 * pair + index).padStart(2, '0');
        assert.ok(keys.get(channel).includes('"ChannelName"="' + name + (index ? ' R"' : ' L"')));
      }
    }
  }
  assert.ok(keys.get(root + 'Config\\StreamFormatOut_02').includes('"DefaultVirtualChannelProfile"="te_e2x2_vc_out"'));
  assert.ok(keys.get(root + 'Plugin').includes('"WeightRegistryFormat"=hex:01,00,00,00'));
  assertDefaultPlaybackWeights(keys.get(root + 'Plugin'), 12);
  assert.equal(built.categories.length, 12);
});

test('profile source aliases label ASIO channels while Windows endpoint names stay numbered', () => {
  const sources = [...profile.sources];
  sources[0] = 'Studio Return';
  const { apply, expects } = generateRegistry({ ...profile, sources }, stock());
  assert.equal(expects[0].name, 'Virt Out 1/2');
  assert.equal(expects[6].name, 'Virt In 1/2');
  const { keys } = parseReg(apply);
  for (const direction of ['out', 'in']) {
    const channel = [...keys].find(([key]) => key.endsWith('te_e2x2_vc_' + direction + '\\Vchan_00'));
    assert.ok(channel[1].includes('"ChannelName"="Studio Return L"'));
  }
});

test('twelve-pair registry plan preserves all six original GUIDs and adds unique numbered pins', () => {
  const sources = Array.from({ length: 12 }, (_, i) => `Virt Out ${i * 2 + 1}/${i * 2 + 2}`);
  const routes = sources.map((_, fromPair) => ({ fromPair, to: 'monitor' }));
  const original = generateRegistry(profile, stock());
  const expanded = generateRegistry({ sources, routes }, stock());
  assert.equal(expanded.expects.length, 24);
  assert.equal(new Set(expanded.categories).size, 24);
  assert.ok(original.categories.every(pin => expanded.categories.includes(pin)));
  assert.deepEqual(expanded.expects.filter(pair => pair.name.endsWith('23/24')), [
    { name: 'Virt Out 23/24', side: 'playback', key: 'sd16' },
    { name: 'Virt In 23/24', side: 'recording', key: 'sd17' },
  ]);
  const { keys } = parseReg(expanded.apply);
  const plugin = [...keys].find(([key]) => key.endsWith('\\Plugin'))[1];
  assertDefaultPlaybackWeights(plugin, 24);
});

function assertDefaultPlaybackWeights(values, channels) {
  const weights = new Map(values.map(value => value.split('=')));
  for (let input = 0; input < channels; input++) {
    for (let output = 0; output < channels; output++) {
      assert.equal(weights.get(`"w_VirtIn${input}_VirtOut${output}"`), weightBinary(0));
    }
    for (const output of [0, 1]) {
      assert.equal(weights.get(`"w_VirtIn${input}_DevOut${output}"`), weightBinary(input % 2 === output ? dbToQ824() : 0));
    }
  }
}

test('rollback accounts for every planned value and preserves existing registry trees', () => {
  const state = stock();
  state.shape.push({ path: 'Plugin', valueNames: ['Unrelated'] });
  const { apply, rollback } = generateRegistry(profile, state);
  const restore = parseReg(rollback);
  for (const [key, values] of parseReg(apply).keys) {
    if (restore.deleted.some(root => root === key || key.startsWith(root + '\\'))) continue;
    const removals = restore.keys.get(key);
    for (const value of values) assert.ok(removals?.includes(value.replace(/=.*/, '=-')), value);
  }
  assert.ok(!restore.deleted.some(path => /\\(Plugin|Config|plb|rec)$/.test(path)));
  assert.ok(!rollback.toString('utf16le').includes('Unrelated'));
  state.shape.find(row => row.path === 'Plugin').valueNames.push('WeightRegistryFormat');
  assert.throws(() => generateRegistry(profile, state), /Registry value already exists/);
});

test('omitted routes override the mixer default diagonal', () => {
  const input = { ...profile, routes: [{ fromPair: 0, to: 'loopback', toPair: 1 }] };
  const { keys } = parseReg(generateRegistry(input, stock()).apply);
  const values = [...keys].find(([key]) => key.endsWith('\\Plugin'))[1];
  assert.ok(values.includes('"w_VirtIn0_VirtOut0"=hex:00,00,00,00'));
  assert.ok(values.includes('"w_VirtIn0_VirtOut2"=hex:00,00,00,01'));
});

test('linear gain conversion and little-endian registry serialization', () => {
  assert.equal(dbToQ824(), 0x01000000);
  assert.equal(dbToQ824(-20), 1677722);
  assert.equal(weightBinary(0x01000000), 'hex:00,00,00,01');
  assert.equal(weightBinary(1), 'hex:01,00,00,00');
  assert.throws(() => dbToQ824(13), /mixer limit/);
  assert.throws(() => dbToQ824(Number.NaN), /finite/);
});

const good = join(projectRoot, '_inspect/wavelink-574/3.0.0.266/ElgatoUsbAudio_mixer.sys');
const bad = join(projectRoot, '_inspect/wavelink-driver/3.0.0.508/ElgatoUsbAudio_mixer.sys');
test('read-only verification accepts the audited 5.74 pair and rejects 6.16', {
  skip: process.env.TOPPING_LIVE_SMOKE !== '1' || process.platform !== 'win32' || !existsSync(good) || !existsSync(bad),
}, () => {
  const state = readLiveState();
  assert.equal(verifyMixer(good, state).handshake.pluginVersion, '0x5004A');
  assert.throws(() => verifyMixer(bad, state), /FileVersion mismatch/);
});
