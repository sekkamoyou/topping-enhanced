import { devicePattern, digest, mediaRoot } from './windows.mjs';

const pinCategory = '{DFF21FE3-F70F-11D0-B917-00A0C9223196}';
const unity = 0x01000000;

export function dbToQ824(db = 0) {
  if (!Number.isFinite(db)) throw new Error('gainDb must be a finite number.');
  const gain = Math.round(unity * 10 ** (db / 20));
  if (!Number.isSafeInteger(gain) || gain > 0x04000000) {
    throw new Error('gainDb exceeds the mixer limit of 4 × linear gain.');
  }
  return gain;
}

function hex(bytes) {
  return [...bytes].map(byte => byte.toString(16).padStart(2, '0')).join(',');
}

export function weightBinary(gain) {
  const bytes = Buffer.alloc(4);
  bytes.writeUInt32LE(gain);
  return 'hex:' + hex(bytes);
}

function quote(value) {
  if (/[\x00-\x1f\x7f]/u.test(value)) throw new Error('Registry strings may not contain control characters.');
  return '"' + value.replaceAll('\\', '\\\\').replaceAll('"', '\\"') + '"';
}

function encodeRegistry(lines) {
  return Buffer.from('\ufeffWindows Registry Editor Version 5.00\r\n\r\n' + lines.join('\r\n') + '\r\n', 'utf16le');
}

function guidFor(side, slot) {
  const bytes = Buffer.from(digest('topping-enhanced/e2x2-otg/' + side + '/' + slot).slice(0, 32), 'hex');
  bytes[6] = (bytes[6] & 0x0f) | 0x80;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const id = bytes.toString('hex');
  return '{' + [id.slice(0, 8), id.slice(8, 12), id.slice(12, 16), id.slice(16, 20), id.slice(20)].join('-') + '}';
}

export function deviceCounts(state) {
  const result = {};
  for (const side of ['plb', 'rec']) {
    const rows = state.physical[side];
    if (!rows.length || rows.some(row => row.locations.some(loc => loc.virtual))) {
      throw new Error('Build requires the stock physical profiles. Run the appropriate rollback first.');
    }
    const indices = rows.map(({ key }) => Number(key.slice(2)));
    if (indices.some(index => !Number.isSafeInteger(index) || index < 1)) throw new Error('Invalid sound-device index.');
    result[side] = Math.max(...indices);
  }
  return result;
}

export function buildFingerprint(state) {
  return digest(JSON.stringify({
    computer: state.computer,
    instanceId: state.instanceId,
    driverSha256: state.driverSha256,
    upperFilters: state.upperFilters,
    physical: { plb: state.physical.plb, rec: state.physical.rec },
    shape: state.shape,
    endpoints: state.endpoints,
  }));
}

export function generateRegistry(profile, state) {
  if (!devicePattern.test(state.instanceId)) throw new Error('Unexpected registry target.');
  if (state.upperFilters.some(name => /^tusbaudiodsp_mixer$/i.test(name))) throw new Error('Mixer filter is already configured.');
  const sources = profile.sources;
  if (!Array.isArray(sources) || sources.length < 1 || sources.length > 12 ||
      sources.some(name => typeof name !== 'string' || !name.trim() || name.length > 20) ||
      new Set(sources.map(name => name.toLowerCase())).size !== sources.length ||
      !Array.isArray(profile.routes)) {
    throw new Error('Profile needs 1–12 unique source names (1–20 characters) and a routes array.');
  }
  const maxIndex = deviceCounts(state);
  const playback = state.physical.plb.find(row => row.name === 'Playback 1/2');
  if (JSON.stringify(playback?.locations.map(loc => loc.index)) !== '[0,1]') {
    throw new Error('Expected physical Playback 1/2 on DevOut 0/1.');
  }

  const base = 'SYSTEM\\CurrentControlSet\\Enum\\' + state.instanceId + '\\Device Parameters';
  const live = new Map(state.shape.map(row => [row.path.toLowerCase(), row.valueNames.map(name => name.toLowerCase())]));
  const media = new Set(state.mediaCategoryKeys.map(key => key.toLowerCase()));
  const entries = new Map();
  const removal = new Set();
  const expects = [];
  const categories = [];

  function record(path, value, data) {
    if (!entries.has(path)) entries.set(path, []);
    entries.get(path).push({ value, data });
  }
  function own(relative) {
    const prefix = relative.toLowerCase();
    if (live.has(prefix) || [...live.keys()].some(path => path.startsWith(prefix + '\\'))) {
      throw new Error('Registry subtree already exists: ' + relative);
    }
    const full = base + '\\' + relative;
    removal.add(full);
  }
  function add(relative, value, data) {
    if (live.get(relative.toLowerCase())?.includes(value.toLowerCase())) {
      throw new Error('Registry value already exists: ' + relative + '\\' + value);
    }
    const full = base + '\\' + relative;
    record(full, value, data);
  }
  function dword(relative, value, number) {
    add(relative, value, 'dword:' + number.toString(16).padStart(8, '0'));
  }
  function str(relative, value, data) {
    add(relative, value, quote(data));
  }

  const config = 'Config';
  const virtual = config + '\\VirtualChannelProfiles';
  const sound = config + '\\SoundDeviceProfiles';
  const configTreeExisted = live.has(config.toLowerCase());
  if (!configTreeExisted || !live.has(sound.toLowerCase())) throw new Error('Stock Config/SoundDeviceProfiles are missing.');
  dword(config, 'EnablePlugin', 1);
  if (!live.has(virtual.toLowerCase())) own(virtual);
  const plugin = 'Plugin';
  if (!live.has(plugin.toLowerCase())) own(plugin);
  const profileSpecs = [
    { side: 'plb', direction: 'playback', label: 'Out', branch: 'Out', name: 'te_e2x2_vc_out' },
    { side: 'rec', direction: 'recording', label: 'In', branch: 'In', name: 'te_e2x2_vc_in' },
  ];

  for (const spec of profileSpecs) {
    const root = virtual + '\\' + spec.name;
    own(root);
    const stream = new RegExp('^Config\\\\StreamFormat' + spec.branch + '_[0-9]+$', 'i');
    const formats = state.shape.map(row => row.path).filter(path => stream.test(path));
    if (!formats.length) throw new Error('No live stream formats found for ' + spec.side);
    for (const format of formats) str(format, 'DefaultVirtualChannelProfile', spec.name);

    for (const [pair, source] of sources.entries()) {
      const first = pair * 2;
      const pairNumber = (first + 1) + '/' + (first + 2);
      const name = 'Virt ' + spec.label + ' ' + pairNumber;
      const channelName = source === 'Virt Out ' + pairNumber ? name : source;
      const key = sound + '\\' + spec.side + '\\sd' + (maxIndex[spec.side] + pair + 1);
      own(key);
      const pin = guidFor(spec.side, pair);
      if (media.has(pin.toLowerCase())) throw new Error('Media category already exists: ' + pin);
      const pinPath = mediaRoot + '\\' + pin;
      categories.push(pinPath);
      removal.add(pinPath);
      record(pinPath, 'Name', quote(name));
      record(pinPath, 'Display', 'hex:00,00,00,00');
      str(key, 'DisplayName', name);
      str(key, 'PinCategoryGuid', pinCategory);
      str(key, 'PinNameGuid', pin);
      dword(key, 'Type', 0);

      for (const [loc, suffix] of ['L', 'R'].entries()) {
        const number = first + loc;
        const channel = root + '\\Vchan_' + String(number).padStart(2, '0');
        str(channel, 'ChannelName', channelName + ' ' + suffix);
        dword(channel, 'ExposeToAsio', 1);
        dword(channel, 'Hidden', 0);
        const location = key + '\\Loc_0' + loc;
        dword(location, 'ChannelIndex', number);
        dword(location, 'Virtual', 1);
      }
      expects.push({ name, side: spec.direction, key: key.split('\\').at(-1) });
    }
  }

  // The host uses the active USB format for BitsPerSample when that value is absent.
  // The mixer reads its configuration via the Plugin registry callbacks.
  add(plugin, 'WeightRegistryFormat', weightBinary(1));
  add(plugin, 'Process_VirtIn_DevOut', weightBinary(1));
  add(plugin, 'Process_VirtIn_VirtOut', weightBinary(1));
  const gains = new Map();
  for (const route of profile.routes) {
    const { fromPair, to, toPair, gainDb } = route;
    if (!Number.isInteger(fromPair) || fromPair < 0 || fromPair >= sources.length ||
        !['loopback', 'monitor'].includes(to) ||
        (to === 'loopback' && (!Number.isInteger(toPair) || toPair < 0 || toPair >= sources.length)) ||
        (to === 'monitor' && toPair !== undefined)) {
      throw new Error('Invalid route: ' + JSON.stringify(route));
    }
    const group = to === 'loopback' ? 'VirtOut' : 'DevOut';
    const output = to === 'loopback' ? toPair * 2 : 0;
    const gain = dbToQ824(gainDb);
    for (const channel of [0, 1]) {
      const name = 'w_VirtIn' + (fromPair * 2 + channel) + '_' + group + (output + channel);
      if (gains.has(name)) throw new Error('Duplicate route: ' + name);
      gains.set(name, gain);
    }
  }
  if (!gains.size) throw new Error('At least one route is required.');
  // The mixer starts with a unity diagonal. Explicit zeros make omitted virtual routes silent.
  const physicalOutputs = Math.max(...state.physical.plb.flatMap(row => row.locations.map(loc => loc.index))) + 1;
  const virtualChannels = sources.length * 2;
  for (let input = 0; input < virtualChannels; input++) {
    for (const [group, count] of [['VirtOut', virtualChannels], ['DevOut', physicalOutputs]]) {
      for (let output = 0; output < count; output++) {
        const name = 'w_VirtIn' + input + '_' + group + output;
        add(plugin, name, weightBinary(gains.get(name) ?? 0));
      }
    }
  }

  const registryKey = path => 'HKEY_LOCAL_MACHINE\\' + path;
  const removedByTree = path => [...removal].some(root => path === root || path.startsWith(root + '\\'));
  const applyLines = [];
  const rollbackLines = [];
  for (const [path, values] of entries) {
    applyLines.push('[' + registryKey(path) + ']', ...values.map(({ value, data }) => quote(value) + '=' + data), '');
    if (!removedByTree(path)) {
      rollbackLines.push('[' + registryKey(path) + ']', ...values.map(({ value }) => quote(value) + '=-'), '');
    }
  }
  for (const path of [...removal].filter(path => ![...removal].some(parent => path.startsWith(parent + '\\'))).reverse()) {
    rollbackLines.push('[-' + registryKey(path) + ']', '');
  }
  return { apply: encodeRegistry(applyLines), rollback: encodeRegistry(rollbackLines), maxIndex, expects, categories };
}
