'use strict';
const crypto = require('crypto');
const fs = require('fs');
const path = require('path');
const os = require('os');
const { qrRows } = require('./pairing-qr');
const COOKIE = 'police_tablet_device';
const TTL = 120000;
const MAX_DEVICES = 64;
const hash = value => crypto.createHash('sha256').update(value).digest('hex');
const equal = (a, b) => typeof a === 'string' && typeof b === 'string' && a.length === b.length && crypto.timingSafeEqual(Buffer.from(a), Buffer.from(b));

function lanAddresses() {
  const values = [];
  for (const [name, entries] of Object.entries(os.networkInterfaces())) {
    if (/virtualbox|vethernet|wsl|hyper-v|tap-windows|bluetooth|loopback|vpn|mullvad|wireguard/i.test(name)) continue;
    for (const item of entries || []) {
      if (item.internal || item.family !== 'IPv4') continue;
      const octets = item.address.split('.').map(Number);
      if (octets.length !== 4 || octets[3] === 0 || octets[3] === 255) continue;
      if (octets[0] === 10 || octets[0] === 192 && octets[1] === 168 || octets[0] === 172 && octets[1] >= 16 && octets[1] <= 31) values.push(item.address);
    }
  }
  return [...new Set(values)];
}

class Pairing {
  constructor(directory, { now = Date.now, addresses = lanAddresses } = {}) {
    this.file = path.join(directory, 'paired-devices.json');
    this.now = now; this.addresses = addresses;
    this.pending = null;
    this.devices = [];
    try {
      const data = JSON.parse(fs.readFileSync(this.file, 'utf8'));
      if (Array.isArray(data)) this.devices = data.filter(x => /^[a-f0-9]{64}$/.test(x?.hash) && Number.isFinite(x?.expires) && x.expires > this.now()).slice(-MAX_DEVICES);
    } catch (_) {}
  }
  issue(port) {
    const code = crypto.randomBytes(16).toString('hex');
    this.pending = { hash: hash(code), expires: this.now() + TTL };
    const urls = this.addresses().map(address => `http://${address}:${port}/pair?code=${code}`);
    return { urls, qr: urls.length ? qrRows(urls[0]) : [], expiresIn: TTL / 1000, pairedDevices: this.devices.filter(x => x.expires > this.now()).length };
  }
  authorize(cookieHeader) {
    const cookie = String(cookieHeader || '').split(';').map(x => x.trim()).find(x => x.startsWith(COOKIE + '='));
    const token = cookie?.slice(COOKIE.length + 1);
    if (!/^[a-f0-9]{64}$/.test(token || '')) return false;
    const key = hash(token);
    return this.devices.some(x => x.expires > this.now() && equal(x.hash, key));
  }
  redeem(code) {
    if (typeof code !== 'string' || !/^[a-f0-9]{32}$/.test(code) || !this.pending || this.pending.expires <= this.now() || !equal(this.pending.hash, hash(code))) return null;
    const token = crypto.randomBytes(32).toString('hex');
    const maxAge = 365 * 24 * 60 * 60;
    const next = this.devices.filter(x => x.expires > this.now()).slice(-(MAX_DEVICES - 1));
    next.push({ hash: hash(token), expires: this.now() + maxAge * 1000 });
    const temporary = this.file + '.' + process.pid + '.tmp';
    fs.writeFileSync(temporary, JSON.stringify(next, null, 2), { mode: 0o600 });
    fs.renameSync(temporary, this.file);
    this.devices = next; this.pending = null;
    // HTTP on a trusted LAN: Secure cannot be set without HTTPS. Never port-forward.
    return `${COOKIE}=${token}; HttpOnly; SameSite=Lax; Path=/; Max-Age=${maxAge}`;
  }
  reset() {
    if (fs.existsSync(this.file)) fs.unlinkSync(this.file);
    this.devices = []; this.pending = null;
  }
}

function pairingPage(result) {
  const escape = value => String(value).replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'})[c]);
  const cells = result.qr.map((row, y) => [...row].map((value, x) => value === '1' ? `<rect x="${x+4}" y="${y+4}" width="1" height="1"/>` : '').join('')).join('');
  const qr = result.qr.length ? `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 41 41" width="328" height="328" shape-rendering="crispEdges"><rect width="41" height="41" fill="white"/><g fill="black">${cells}</g></svg>` : '<p>No eligible LAN IPv4 address detected.</p>';
  return `<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Police Tablet · Pairing</title><body style="background:#101820;color:#eee;font:18px system-ui;padding:24px"><h1>Connect your police tablet</h1><p>Scan on the same trusted Wi-Fi. This single-use code expires in two minutes.</p>${qr}<p>${result.urls.map(escape).join('<br>')}</p><p>Reload this page to generate a new code. Paired devices: ${result.pairedDevices}.</p></body>`;
}
module.exports = { Pairing, pairingPage, lanAddresses };
