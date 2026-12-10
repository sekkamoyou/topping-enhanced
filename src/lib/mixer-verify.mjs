import { readFileSync, realpathSync } from 'node:fs';
import { resolve } from 'node:path';
import { digest, powershell, psLiteral } from './windows.mjs';

const compatible = {
  version: '5.74.0.0',
  driver: '52F77ABAA22F35AC7C66500A689CCA3B1C9486DBECABBD26CF1B22226F72CA16',
  mixer: '06920794787F506F688F4472BA8B20CAB93CCD4DB0BDD86C0D0EDBC48E1ADDE7',
};
const guid = '8bcd47ea19ed9e42a183af9f8e3e33ee';

function readPe(bytes) {
  if (bytes.readUInt16LE(0) !== 0x5a4d) throw new Error('Expected a PE executable.');
  const header = bytes.readUInt32LE(0x3c);
  if (bytes.readUInt32LE(header) !== 0x4550 || bytes.readUInt16LE(header + 4) !== 0x8664 ||
      bytes.readUInt16LE(header + 24) !== 0x20b) throw new Error('Expected AMD64 PE32+.');
  const imageBase = bytes.readBigUInt64LE(header + 48);
  const count = bytes.readUInt16LE(header + 6);
  const start = header + 24 + bytes.readUInt16LE(header + 20);
  const sections = Array.from({ length: count }, (_, index) => {
    const pos = start + index * 40;
    return { rva: bytes.readUInt32LE(pos + 12), size: bytes.readUInt32LE(pos + 16), offset: bytes.readUInt32LE(pos + 20) };
  });
  function at(rva, length) {
    const section = sections.find(row => rva >= row.rva && rva + length <= row.rva + row.size);
    if (!section) throw new Error('Handshake RVA is outside the image.');
    const offset = section.offset + rva - section.rva;
    if (offset + length > bytes.length) throw new Error('Truncated PE section.');
    return bytes.subarray(offset, offset + length);
  }
  return { at, imageBase };
}

function expectBytes(pe, address, expected, description) {
  if (pe.at(address, expected.length / 2).toString('hex') !== expected) {
    throw new Error('Binary handshake mismatch: ' + description);
  }
}

export function verifyHandshake(driverBytes, mixerBytes) {
  // Pin the images used for the RVA-based audit, including their signed contents.
  if (digest(driverBytes) !== compatible.driver || digest(mixerBytes) !== compatible.mixer) {
    throw new Error('Driver or mixer differs from the audited signed 5.74.0.0 pair.');
  }
  const driver = readPe(driverBytes);
  const mixer = readPe(mixerBytes);
  const topGuid = Buffer.concat([0x3729a, 0x372a1, 0x372a8, 0x372af].map(address => driver.at(address + 3, 4)));
  if (topGuid.toString('hex') !== guid) throw new Error('Unexpected TOPPING query GUID.');
  expectBytes(mixer, 0x8638, guid, 'mixer query GUID');
  expectBytes(driver, 0x37387 + 3, '28004a05', 'TOPPING request size/version');
  expectBytes(driver, 0x374ce, '3d4a000500741d', 'TOPPING plugin version comparison');
  expectBytes(mixer, 0x5117, 'b84a05000066413bc17431', 'mixer version equality');
  expectBytes(mixer, 0x5153, 'b82800000066413bc0740d', 'mixer size equality');
  if (mixer.at(0x8360, 8).readBigUInt64LE() !== mixer.imageBase + 0x2570n) {
    throw new Error('Unexpected plugin version method pointer.');
  }
  expectBytes(mixer, 0x2570, 'b84a000500c3', 'plugin object version return');
  return { guid: '{ea47cd8b-ed19-429e-a183-af9f8e3e33ee}', interfaceVersion: '0x054A', size: '0x28', pluginVersion: '0x5004A' };
}

export function verifyMixer(path, state) {
  const mixerPath = realpathSync(resolve(path));
  const metadata = JSON.parse(powershell(
    '$p=' + psLiteral(mixerPath) + '; $v=(Get-Item -LiteralPath $p).VersionInfo; ' +
    '$s=Get-AuthenticodeSignature -LiteralPath $p; ' +
    '[pscustomobject]@{fileVersion=$v.FileVersion; originalFilename=$v.OriginalFilename; status=[string]$s.Status; signer=$s.SignerCertificate.Subject; sha256=(Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash}|ConvertTo-Json -Compress',
  ));
  if (metadata.status !== 'Valid' || !metadata.signer?.startsWith('CN=Microsoft Windows Hardware Compatibility Publisher,')) {
    throw new Error('Mixer must have a valid Microsoft Windows Hardware Compatibility Publisher signature.');
  }
  if (metadata.originalFilename !== 'tusbaudiodsp_mixer.sys') throw new Error('Unexpected mixer OriginalFilename.');
  if (metadata.fileVersion !== state.driverFileVersion || state.driverFileVersion !== compatible.version) {
    throw new Error('FileVersion mismatch: mixer ' + metadata.fileVersion + ', TOPPING ' + state.driverFileVersion + '.');
  }
  const mixer = readFileSync(mixerPath);
  const driver = readFileSync(state.driverPath);
  if (digest(mixer) !== metadata.sha256 || digest(driver) !== state.driverSha256) {
    throw new Error('Driver bytes changed during verification.');
  }
  return { path: mixerPath, ...metadata, handshake: verifyHandshake(driver, mixer) };
}
