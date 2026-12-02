'use strict';
// ISO/IEC 18004 byte mode, version 4-L (80 data + 20 ECC codewords), mask 0.
// This fixed-size encoder is intentionally limited to the short ASCII pairing URL.
function qrRows(text) {
  const bytes = Buffer.from(text, 'utf8');
  if (bytes.length > 78) throw new RangeError('Pairing URL exceeds QR v4-L capacity');
  const bits = [];
  const append = (value, n) => { for (let i = n - 1; i >= 0; i--) bits.push((value >>> i) & 1); };
  append(4, 4); append(bytes.length, 8);
  for (const byte of bytes) append(byte, 8);
  append(0, Math.min(4, 640 - bits.length));
  while (bits.length % 8) bits.push(0);
  const data = [];
  for (let i = 0; i < bits.length; i += 8) data.push(bits.slice(i, i + 8).reduce((a, b) => a * 2 + b, 0));
  for (let i = 0; data.length < 80; i++) data.push(i % 2 ? 0x11 : 0xec);
  const mul = (a, b) => {
    let c = 0;
    while (b) { if (b & 1) c ^= a; b >>>= 1; a <<= 1; if (a & 0x100) a ^= 0x11d; }
    return c;
  };
  let generator = [1], root = 1;
  for (let i = 0; i < 20; i++) {
    const next = new Array(generator.length + 1).fill(0);
    generator.forEach((v, j) => { next[j] ^= v; next[j + 1] ^= mul(v, root); });
    generator = next; root = mul(root, 2);
  }
  const work = data.concat(new Array(20).fill(0));
  for (let i = 0; i < data.length; i++) {
    const factor = work[i];
    for (let j = 0; j < generator.length; j++) work[i + j] ^= mul(generator[j], factor);
  }
  const codewords = data.concat(work.slice(80));
  const size = 33;
  const grid = Array.from({ length: size }, () => new Array(size).fill(null));
  const set = (x, y, v) => { if (x >= 0 && y >= 0 && x < size && y < size) grid[y][x] = Number(Boolean(v)); };
  for (let i = 0; i < size; i++) { set(6, i, i % 2 === 0); set(i, 6, i % 2 === 0); }
  for (const [cx, cy] of [[3, 3], [size - 4, 3], [3, size - 4]]) {
    for (let y = -4; y <= 4; y++) for (let x = -4; x <= 4; x++) {
      const d = Math.max(Math.abs(x), Math.abs(y)); set(cx + x, cy + y, d !== 2 && d !== 4);
    }
  }
  for (let y = -2; y <= 2; y++) for (let x = -2; x <= 2; x++) set(26 + x, 26 + y, Math.max(Math.abs(x), Math.abs(y)) !== 1);
  const formatData = 8; // ECC L = 01, mask = 000.
  let rem = formatData;
  for (let i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >>> 9) * 0x537);
  const format = ((formatData << 10) | rem) ^ 0x5412;
  const bit = i => (format >>> i) & 1;
  for (let i = 0; i <= 5; i++) set(8, i, bit(i));
  set(8, 7, bit(6)); set(8, 8, bit(7)); set(7, 8, bit(8));
  for (let i = 9; i < 15; i++) set(14 - i, 8, bit(i));
  for (let i = 0; i < 8; i++) set(size - 1 - i, 8, bit(i));
  for (let i = 8; i < 15; i++) set(8, size - 15 + i, bit(i));
  set(8, size - 8, 1);
  let cursor = 0;
  for (let right = size - 1; right >= 1; right -= 2) {
    if (right === 6) right = 5;
    for (let v = 0; v < size; v++) {
      const y = ((right + 1) & 2) === 0 ? size - 1 - v : v;
      for (let j = 0; j < 2; j++) {
        const x = right - j;
        if (grid[y][x] !== null) continue;
        const b = cursor < 800 ? (codewords[cursor >>> 3] >>> (7 - (cursor & 7))) & 1 : 0;
        set(x, y, b ^ Number((x + y) % 2 === 0)); cursor++;
      }
    }
  }
  if (cursor !== 807) throw new Error('Invalid QR matrix capacity');
  return grid.map(row => row.join(''));
}
module.exports = { qrRows };
