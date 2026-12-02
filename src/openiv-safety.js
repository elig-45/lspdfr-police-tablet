'use strict';

const { execFile } = require('node:child_process');
const path = require('node:path');
const { promisify } = require('node:util');

const execFileAsync = promisify(execFile);

async function assertOpenIVNotEditing() {
  if (process.platform !== 'win32') return;
  const checkScript = path.join(__dirname, '..', 'tools', 'check-openiv-edit.ps1');
  try {
    await execFileAsync('powershell.exe', ['-NoProfile', '-NonInteractive', '-File', checkScript], {
      windowsHide: true,
      timeout: 5000,
      maxBuffer: 1024 * 1024
    });
  } catch (error) {
    if (error.code === 9) {
      const windows = String(error.stdout || '').trim();
      const blocked = new Error('OpenIV est en mode édition' + (windows ? ' (' + windows.replace(/[\r\n]+/g, ' · ') + ')' : '') + '. Ferme cette session avant de scanner; aucune nouvelle archive GTA V n’a été lue.');
      blocked.code = 'OPENIV_EDIT_MODE';
      throw blocked;
    }
    const unavailable = new Error('Impossible de vérifier l’état d’OpenIV; scan annulé par sécurité. ' + error.message);
    unavailable.code = 'OPENIV_CHECK_FAILED';
    throw unavailable;
  }
}

function isOpenIVSafetyError(error) {
  return !!error && (error.code === 'OPENIV_EDIT_MODE' || error.code === 'OPENIV_CHECK_FAILED');
}

module.exports = { assertOpenIVNotEditing, isOpenIVSafetyError };
