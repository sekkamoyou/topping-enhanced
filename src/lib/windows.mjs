import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { fileURLToPath } from 'node:url';

export const mediaRoot = 'SYSTEM\\CurrentControlSet\\Control\\MediaCategories';
export const devicePattern = /^USB\\VID_152A&PID_8756\\[A-Z0-9&_-]+$/i;
export const projectRoot = fileURLToPath(new URL('../../', import.meta.url));

export function digest(bytes) {
  return createHash('sha256').update(bytes).digest('hex').toUpperCase();
}

export function psLiteral(value) {
  return "'" + value.replaceAll("'", "''") + "'";
}

export function powershell(script) {
  const setup = "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);\n";
  try {
    return execFileSync('powershell.exe', [
      '-NoLogo', '-NoProfile', '-NonInteractive', '-EncodedCommand',
      Buffer.from(setup + script, 'utf16le').toString('base64'),
    ], { encoding: 'utf8', maxBuffer: 8 * 1024 * 1024, windowsHide: true }).trim();
  } catch (error) {
    throw new Error(error.stderr?.toString().trim() || error.message, { cause: error });
  }
}

export function readLiveState() {
  return JSON.parse(powershell('& ' + psLiteral(fileURLToPath(new URL('../../scripts/read-state.ps1', import.meta.url)))));
}
