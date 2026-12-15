// Count exact zero runs in stereo signed 16-bit PCM. A four-byte frame may
// straddle pipe reads. Exclude leading/trailing silence on each track.
export async function scanStereo(chunks) {
  const gaps = [];
  let frames = 0, zeros = 0, tail = Buffer.alloc(0);
  for await (const chunk of chunks) {
    const data = tail.length ? Buffer.concat([tail, chunk]) : chunk;
    const end = data.length - data.length % 4;
    for (let i = 0; i < end; i += 4, frames++) {
      if (data.readUInt32LE(i) === 0) {
        zeros++;
      } else {
        if (zeros >= 32 && frames > zeros) gaps.push({ start: frames - zeros, length: zeros });
        zeros = 0;
      }
    }
    tail = data.subarray(end);
  }
  if (tail.length || !frames) throw new Error('Missing or incomplete stereo PCM frames.');
  return { frames, gaps };
}

// Require exactly matching start positions and lengths. No padding, offset
// correction or interpolation that could create a coincident silence.
export function simultaneousGaps(tracks) {
  if (tracks.length < 2) throw new Error('Select at least two separate audio tracks.');
  const lookup = tracks.slice(1).map(t => new Map(t.gaps.map(g => [g.start, g.length])));
  return tracks[0].gaps.filter(g => lookup.every(m => m.get(g.start) === g.length));
}
