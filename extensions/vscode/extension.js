'use strict';

const path = require('node:path');
const fs = require('node:fs/promises');
const { randomUUID } = require('node:crypto');
const token = () => randomUUID().replaceAll('-', '');
const key = 'daybreak.workspace.v1';
let close;

async function ensureFolder(base) {
  if (!/^[a-z]:\\/i.test(base) || path.normalize(base) !== base) throw Error('Local storage required');
  const root = path.parse(base).root;
  let directory = root;
  const local = base.slice(root.length).split(path.sep).filter(Boolean);
  for (const part of [...local, 'Harten', 'Daybreak', 'vscode']) {
    directory = path.join(directory, part);
    if (directory.length > base.length) {
      try { await fs.mkdir(directory); }
      catch (e) { if (e.code !== 'EEXIST') throw e; }
    }
    const info = await fs.lstat(directory);
    if (!info.isDirectory() || info.isSymbolicLink()) throw Error('Unsupported storage path');
  }
  return directory;
}

// A random filename per editor window avoids collisions between window
// reloads, VS Code profiles and multiple windows on the same workspace.
function writer(base, windowId) {
  const leaf = 'window-' + windowId + '.json';
  return async data => {
    const dir = await ensureFolder(base);
    const file = path.join(dir, leaf);
    const tmp = file + '.tmp-' + token();
    await fs.writeFile(tmp, data, { flag: 'wx' });
    try { await fs.rename(tmp, file); }
    catch (e) { await fs.unlink(tmp).catch(() => {}); throw e; }
  };
}

async function cleanup(base) {
  const dir = await ensureFolder(base);
  let visited = 0;
  for await (const entry of await fs.opendir(dir)) {
    if (++visited > 256) break;
    if (!entry.isFile() || !/^window-[0-9a-f]{32}\.json$/.test(entry.name)) continue;
    const file = path.join(dir, entry.name);
    const info = await fs.lstat(file);
    if (!info.isFile() || info.size > 16384 || Date.now() - info.mtimeMs < 86400000) continue;
    try {
      const data = JSON.parse(await fs.readFile(file, 'utf8'));
      if (data.version === 1 && data.publisher === 'harten.daybreak-activity' &&
          Date.now() - Date.parse(data.heartbeat) >= 86400000) await fs.unlink(file);
    } catch { /* Leave unrecognised or busy files alone. */ }
  }
}

// Only the fields below cross the extension boundary. No editor text,
// task definition, environment, workspace URI or output is serialised.
function observe(api, context, workspace, save, clock = Date.now) {
  const active = new Set(api.tasks.taskExecutions);
  const sessions = new Set();
  if (api.debug.activeDebugSession) sessions.add(api.debug.activeDebugSession.id);
  const ended = new WeakSet();
  const pending = new Map();
  const events = [];
  let serial = Promise.resolve();
  let queued = false, closed = false, warned = false;

  function flush() {
    if (queued) return serial;
    queued = true;
    serial = serial.then(async () => {
      queued = false;
      const data = JSON.stringify({
        publisher: 'harten.daybreak-activity', version: 1, workspace,
        heartbeat: new Date(clock()).toISOString(), closed,
        focused: !closed && api.window.state.focused,
        tasks: closed ? 0 : active.size, debug: closed ? 0 : sessions.size, events
      });
      await save(data);
    }).catch(() => {
      if (!warned && !closed) {
        warned = true;
        api.window.showWarningMessage('Daybreak could not update its local status file. Check access to Local AppData.');
      }
    });
    return serial;
  }

  function record(kind) {
    if (closed) return;
    const at = new Date(Math.max(clock(), Date.parse(events.at(-1)?.at || '') + 1 || 0)).toISOString();
    events.push({ kind, at });
    if (events.length > 48) events.shift();
    flush();
  }

  function finish(execution, code) {
    if (closed || ended.has(execution)) return;
    ended.add(execution);
    clearTimeout(pending.get(execution));
    pending.delete(execution);
    active.delete(execution);
    record(code === 0 ? 'task-ok' : Number.isInteger(code) ? 'task-error' : 'task-stop');
  }

  context.subscriptions.push(
    api.tasks.onDidStartTask(({ execution }) => {
      if (closed || active.has(execution)) return;
      active.add(execution);
      record('task-start');
    }),
    api.tasks.onDidEndTaskProcess(e => finish(e.execution, e.exitCode)),
    api.tasks.onDidEndTask(({ execution }) => {
      if (closed || ended.has(execution) || pending.has(execution)) return;
      // Some tasks have no process, and a cancelled process may have no
      // exit code. Never claim success without an explicit zero.
      pending.set(execution, setTimeout(() => finish(execution), 250));
    }),
    api.debug.onDidStartDebugSession(s => {
      if (closed || sessions.has(s.id)) return;
      sessions.add(s.id);
      record('debug-start');
    }),
    api.debug.onDidTerminateDebugSession(s => {
      if (closed) return;
      sessions.delete(s.id);
      record('debug-stop');
    }),
    api.window.onDidChangeWindowState(() => { if (!closed) flush(); })
  );
  const timer = setInterval(flush, 20000);
  record('ready');
  return async () => {
    clearInterval(timer);
    for (const execution of pending.keys()) finish(execution);
    closed = true;
    await flush();
  };
}

async function activate(context) {
  const api = require('vscode');
  const base = process.env.LOCALAPPDATA;
  if (process.platform !== 'win32' || !base) return;
  let workspace = context.workspaceState.get(key);
  if (typeof workspace !== 'string' || !/^ws-[0-9a-f]{32}$/.test(workspace)) {
    workspace = 'ws-' + token();
    if (api.workspace.workspaceFolders?.length) await context.workspaceState.update(key, workspace);
  }
  context.subscriptions.push(api.commands.registerCommand('harten.daybreak.workspaceCode', () =>
    api.window.showInformationMessage('Daybreak · VS Code workspace ' + workspace.slice(3, 11))));
  close = observe(api, context, workspace, writer(base, token()));
  cleanup(base).catch(() => {});
}
async function deactivate() { if (close) await close(); }

module.exports = { activate, deactivate, observe, writer };
