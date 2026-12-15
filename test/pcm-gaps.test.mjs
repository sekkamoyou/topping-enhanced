import test from 'node:test';
import assert from 'node:assert/strict';
import { scanStereo, simultaneousGaps } from '../src/lib/pcm-gaps.mjs';

function signal(start, zeros = 1024) {
  const raw = Buffer.alloc(4 * 3000, 1);
  raw.fill(0, 0, 4 * 100);
  raw.fill(0, start * 4, (start + zeros) * 4);
  raw.fill(0, 4 * 2700);
  return [raw.subarray(0, 1001), raw.subarray(1001, 1502), raw.subarray(1502)];
}

test('simultaneous silence survives arbitrary packet boundaries and excludes padding', async () => {
  const track = await scanStereo(signal(281));
  assert.equal(track.frames, 3000);
  assert.deepEqual(simultaneousGaps([track, track, track]), [{ start: 281, length: 1024 }]);
  assert.deepEqual(simultaneousGaps([track, await scanStereo(signal(282)), track]), []);
  assert.deepEqual(simultaneousGaps([track, await scanStereo(signal(281, 1023))]), []);
});

test('one silent side, short runs, and an all-zero track do not count', async () => {
  const stereo = Buffer.alloc(4000);
  for (let i = 0; i < stereo.length; i += 4) stereo.writeInt16LE(10, i + 2);
  for (const chunks of [[stereo], signal(281, 31), [Buffer.alloc(4000)]])
    assert.deepEqual((await scanStereo(chunks)).gaps, []);
  await assert.rejects(scanStereo([Buffer.alloc(5)]), /incomplete/);
  await assert.rejects(scanStereo([]), /Missing/);
});
