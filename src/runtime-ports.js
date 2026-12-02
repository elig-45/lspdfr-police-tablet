'use strict';
// Never terminate a process that happens to own the configured port.
async function listenWithFallback(server, preferred, host, excluded = []) {
  const start = Number.isInteger(preferred) && preferred >= 1024 && preferred <= 65535 ? preferred : 8787;
  for (let attempt = 0; attempt < 20; attempt++) {
    const port = 1024 + ((start - 1024 + attempt) % (65536 - 1024));
    if (excluded.includes(port)) continue;
    try {
      await new Promise((resolve, reject) => {
        const failed = error => { server.removeListener('listening', ready); reject(error); };
        const ready = () => { server.removeListener('error', failed); resolve(); };
        server.once('error', failed);
        server.once('listening', ready);
        try { server.listen(port, host); } catch (error) { failed(error); server.removeListener('error', failed); }
      });
      return port;
    } catch (error) {
      if (!['EADDRINUSE', 'EACCES'].includes(error.code)) throw error;
    }
  }
  throw new Error('No available Police Tablet port near ' + start);
}
module.exports = { listenWithFallback };
