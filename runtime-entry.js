'use strict';
// Only the packaged supervisor runs this entry point. The development entry remains server.js.
if (process.env.POLICE_TABLET_MANAGED !== '1' || !process.env.GTA_ROOT) {
  console.error('Managed entry requires the game bridge. Use server.js for development.');
  process.exit(1);
}
// The bridge owns a redirected pipe. Loss of that pipe means its AppDomain/game has exited.
process.stdin.on('end', () => process.exit(0));
process.stdin.on('error', () => process.exit(0));
process.stdin.resume();
require('./server');
