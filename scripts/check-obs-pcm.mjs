import { spawn, execFileSync } from 'node:child_process';
import { statSync } from 'node:fs';
import { resolve } from 'node:path';
import { scanStereo, simultaneousGaps } from '../src/lib/pcm-gaps.mjs';

async function readTrack(input, index) {
  const proc = spawn('ffmpeg', ['-nostdin', ...input, '-map', '0:' + index, '-c:a', 'copy', '-f', 's16le', 'pipe:1'],
    { stdio: ['ignore', 'pipe', 'inherit'], windowsHide: true });
  const done = new Promise((ok, fail) => {
    proc.once('error', fail);
    proc.once('close', code => code === 0 ? ok() : fail(new Error('Could not extract audio stream ' + index)));
  });
  const [result] = await Promise.all([scanStereo(proc.stdout), done]);
  return { index, ...result };
}

async function main([filename, ...indexes]) {
  if (!filename || indexes.some(v => !/^\d+$/.test(v)))
    throw new Error('Usage: node scripts/check-obs-pcm.mjs recording.mkv [streamIndex ...]');
  const path = resolve(filename);
  if (!statSync(path).isFile()) throw new Error('Choose a local MKV file.');
  const input = ['-v', 'error', '-protocol_whitelist', 'file', '-f', 'matroska', '-i', path];
  const { streams } = JSON.parse(execFileSync('ffprobe', [
    ...input, '-select_streams', 'a', '-show_entries', 'stream=index,codec_name,channels,sample_rate,start_time', '-of', 'json'
  ], { encoding: 'utf8', windowsHide: true }));
  const selected = indexes.length ? streams.filter(s => indexes.includes(String(s.index))) : streams;
  if (selected.length < 2 || (indexes.length && selected.length !== indexes.length))
    throw new Error('Select two or more distinct audio stream indexes.');
  const first = selected[0];
  const rate = Number(first.sample_rate);
  if (!(rate > 0) || !Number.isFinite(Number(first.start_time)) ||
      selected.some(s => s.codec_name !== 'pcm_s16le' || s.channels !== 2 ||
        s.sample_rate !== first.sample_rate || s.start_time !== first.start_time))
    throw new Error('Requires stereo PCM s16le tracks with the same rate and start time. Do not transcode.');
  const tracks = [];
  for (const stream of selected) tracks.push(await readTrack(input, stream.index));
  const matches = simultaneousGaps(tracks).map(g => ({
    ...g, secondsFromFirstFrame: g.start / rate, durationMs: 1000 * g.length / rate
  }));
  console.log(JSON.stringify({ rate, tracks: tracks.map(t => ({
    index: t.index, frames: t.frames, interiorZeroRuns: t.gaps.length
  })), matches }, null, 2));
}

main(process.argv.slice(2)).catch(error => {
  console.error(error.message);
  process.exitCode = 1;
});
